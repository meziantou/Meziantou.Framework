using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Meziantou.Framework.Compression.Internals.IO;
using Meziantou.Framework.Compression.Internals;
using Meziantou.Framework.Compression.Internals.Lzma;
using Meziantou.Framework.Compression.Internals.Ppmd;
using Meziantou.Framework.Compression.Internals.SevenZip;

namespace Meziantou.Framework.Compression.Tests;

// The archives of TestData/SevenZip are made by 7-Zip 26.06 (7zz), and by NanaZip 7.0 for Zstandard; TestData/SevenZip/README.md gives the command of each.
public sealed class SevenZipArchiveTests
{
    private const string Password = "password";

    internal static readonly byte[] HelloContent = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("Hello, 7z!\n", 20)));
    internal static readonly byte[] DataContent = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Range(0, 60).Select(i => $"line {i} of the data file\n")));
    internal static readonly byte[] UnicodeContent = Encoding.UTF8.GetBytes("Unicode content: é日本\n");
    internal static readonly byte[] ExecutableContent = CreateExecutableContent();
    internal const string UnicodeName = "Unicodé-日本.txt";

    // 2023-11-14T22:13:20Z, the time of the files of the fixtures
    private static readonly DateTimeOffset FixtureTime = DateTimeOffset.FromUnixTimeSeconds(1700000000);

    internal static string GetPath(string name) => Path.Combine(AppContext.BaseDirectory, "TestData", "SevenZip", name);

    private static byte[] CreateExecutableContent()
    {
        var result = new List<byte>();
        for (var i = 0; i < 600; i++)
        {
            result.AddRange([0x55, 0x48, 0x89, 0xE5, 0xE8]);
            var offset = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(offset, i * 37);
            result.AddRange(offset);
            result.AddRange([0x5D, 0xC3, 0x90]);
        }

        return [.. result];
    }

    private static byte[] ReadAll(ArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    private static SevenZipArchive OpenFixture(string name, string? password = null, long? maxMemoryUsage = null)
    {
        var options = new ArchiveReaderOptions { Password = password };
        if (maxMemoryUsage is { } max)
        {
            options.MaxMemoryUsage = max;
        }

        return new SevenZipArchive(File.OpenRead(GetPath(name)), SevenZipArchiveMode.Read, leaveOpen: false, options, compressionOptions: null);
    }

    private static void AssertStandardContent(SevenZipArchive archive, bool hasUnixFileMode = true)
    {
        Assert.HasCount(6, archive.Entries);
        Assert.Equal(HelloContent, ReadAll(archive.GetEntry("hello.txt")!));
        Assert.Equal(DataContent, ReadAll(archive.GetEntry("sub/data.txt")!));
        Assert.Equal(UnicodeContent, ReadAll(archive.GetEntry(UnicodeName)!));

        var empty = archive.GetEntry("empty.txt")!;
        Assert.False(empty.IsDirectory);
        Assert.Equal(0L, empty.Length);
        Assert.Empty(ReadAll(empty));

        var emptyDirectory = archive.GetEntry("emptydir/")!;
        Assert.True(emptyDirectory.IsDirectory);
        Assert.Equal("emptydir", emptyDirectory.Name);
        Assert.True(archive.GetEntry("sub/")!.IsDirectory);

        var hello = archive.GetEntry("hello.txt")!;
        Assert.Equal((long)HelloContent.Length, hello.Length);
        Assert.Equal(System.IO.Hashing.Crc32.HashToUInt32(HelloContent), hello.Crc32);
        Assert.Equal(FixtureTime, hello.LastWriteTime);
        Assert.Equal(hasUnixFileMode ? UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead : null, hello.UnixFileMode);
        Assert.Equal(FileAttributes.Archive, hello.Attributes);
        Assert.Equal(ArchiveFormat.SevenZip, archive.Format);
    }

    [Theory]
    [InlineData("copy.7z")]
    [InlineData("lzma.7z")]
    [InlineData("lzma2.7z")]
    [InlineData("ppmd.7z")]
    [InlineData("bzip2.7z")]
    [InlineData("deflate.7z")]
    [InlineData("deflate64.7z")]
    [InlineData("delta.7z")]
    [InlineData("nonsolid.7z")]
    [InlineData("headers-uncompressed.7z")]
    [InlineData("times.7z")]
    public void Read_Methods(string name)
    {
        using var archive = OpenFixture(name);
        AssertStandardContent(archive);
    }

    [Theory]
    [InlineData("filter-bcj.7z")]
    [InlineData("filter-ppc.7z")]
    [InlineData("filter-ia64.7z")]
    [InlineData("filter-arm.7z")]
    [InlineData("filter-armt.7z")]
    [InlineData("filter-sparc.7z")]
    [InlineData("filter-arm64.7z")]
    [InlineData("filter-riscv.7z")]
    [InlineData("swap2.7z")]
    [InlineData("swap4.7z")]
    [InlineData("bcj2.7z")]
    public void Read_Filters(string name)
    {
        using var archive = OpenFixture(name);
        Assert.Equal(ExecutableContent, ReadAll(archive.GetEntry("app.exe")!));
        if (archive.GetEntry("hello.txt") is { } hello)
        {
            Assert.Equal(HelloContent, ReadAll(hello));
        }
    }

    [Fact]
    public void Read_Zstandard()
    {
        using var stream = new MemoryStream();
        stream.Write(File.ReadAllBytes(GetPath("zstd.7z")));
        using (var archive = new SevenZipArchive(stream, SevenZipArchiveMode.Read, leaveOpen: true))
        {
            AssertStandardContent(archive, hasUnixFileMode: false);
            Assert.Equal([SevenZipMethodId.Zstandard], archive.Entries.First(entry => entry.Length > 0).Item.Folder!.Coders.Select(coder => coder.MethodId));
        }

        // An update keeps the folder as it is
        using (var archive = new SevenZipArchive(stream, SevenZipArchiveMode.Update, leaveOpen: true))
        {
            using var content = archive.CreateEntry("app.exe").Open();
            content.Write(ExecutableContent);
        }

        using (var archive = new SevenZipArchive(stream, SevenZipArchiveMode.Read, leaveOpen: true))
        {
            Assert.Equal(HelloContent, ReadAll(archive.GetEntry("hello.txt")!));
            Assert.Equal(DataContent, ReadAll(archive.GetEntry("sub/data.txt")!));
            Assert.Equal(UnicodeContent, ReadAll(archive.GetEntry(UnicodeName)!));
            Assert.Equal(ExecutableContent, ReadAll(archive.GetEntry("app.exe")!));
            Assert.Equal([SevenZipMethodId.Zstandard], archive.GetEntry("hello.txt")!.Item.Folder!.Coders.Select(coder => coder.MethodId));
        }
    }

    [Fact]
    public void Read_Zstandard_FilterAndEncryption()
    {
        using var archive = OpenFixture("zstd-bcj-encrypted.7z", Password);
        Assert.Equal(ExecutableContent, ReadAll(archive.GetEntry("app.exe")!));
        Assert.Equal(HelloContent, ReadAll(archive.GetEntry("hello.txt")!));
        Assert.HasCount(3, archive.GetEntry("app.exe")!.Item.Folder!.Coders);
    }

    [Fact]
    public void Read_Zstandard_SeveralBlocks()
    {
        // A block of Zstandard has at most 128 KiB of content
        using var archive = OpenFixture("zstd-large.7z");
        var expected = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Range(0, 20_000).Select(i => $"line {i * 7919 % 100_003} of the data file\n")));
        Assert.Equal(expected, ReadAll(Assert.Single(archive.Entries)));
    }

    [Theory]
    [InlineData(8 * 1024 * 1024, true)]
    [InlineData((8 * 1024 * 1024) - 1, false)]
    public void Read_Zstandard_MaxMemoryUsage(long maxMemoryUsage, bool valid)
    {
        // The headers of the archive do not have the size of the window: the error is reported when the content is read
        var frame = CreateZstandardFrame(HelloContent, windowLog: 23);
        var data = CreateRawArchive(frame, [0x01, .. CreateStreams([frame.Length], [[1, .. ZstandardCoder]], [[HelloContent.Length]]), .. CreateFilesInfo(["a"]), 0x00]);
        using var archive = OpenRaw(data, new ArchiveReaderOptions { MaxMemoryUsage = maxMemoryUsage });
        if (valid)
        {
            Assert.Equal(HelloContent, ReadAll(archive.Entries[0]));
        }
        else
        {
            Assert.Throws<InvalidDataException>(() => ReadAll(archive.Entries[0]));
        }
    }

    [Theory]
    [InlineData(16 * 1024 * 1024, true)]
    [InlineData(12 * 1024 * 1024, false)]
    public void Read_Zstandard_MaxMemoryUsage_IsSharedByTheCodersOfAFolder(long maxMemoryUsage, bool valid)
    {
        // Two coders with a window of 8 MiB: the first one reads the output of the second one
        var inner = CreateZstandardFrame(HelloContent, windowLog: 23);
        var frame = CreateZstandardFrame(inner, windowLog: 23);
        var data = CreateRawArchive(frame, [0x01, .. CreateStreams([frame.Length], [[2, .. ZstandardCoder, .. ZstandardCoder, 0, 1]], [[HelloContent.Length, inner.Length]]), .. CreateFilesInfo(["a"]), 0x00]);
        using var archive = OpenRaw(data, new ArchiveReaderOptions { MaxMemoryUsage = maxMemoryUsage });
        if (valid)
        {
            Assert.Equal(HelloContent, ReadAll(archive.Entries[0]));
        }
        else
        {
            Assert.Throws<InvalidDataException>(() => ReadAll(archive.Entries[0]));
        }
    }

    [Theory]
    [InlineData(8L * 1024 * 1024)] // The memory of one decoder: several ones at the same time would exceed it
    [InlineData(long.MaxValue)]
    public void ExtractInParallel_Zstandard(long maxMemoryUsage)
    {
        var contents = Enumerable.Range(0, 8).Select(i => CreateRandomContent(20_000 + i, seed: i)).ToArray();
        var frames = contents.Select(content => CreateZstandardFrame(content, windowLog: 23)).ToArray();
        var names = Enumerable.Range(0, contents.Length).Select(i => $"{i}.bin").ToArray();
        byte[] header =
        [
            0x01,
            .. CreateStreams([.. frames.Select(frame => frame.Length)], [.. contents.Select(_ => (byte[])[1, .. ZstandardCoder])], [.. contents.Select(content => (int[])[content.Length])]),
            .. CreateFilesInfo(names),
            0x00,
        ];
        using var directory = new ExtractionDirectory();
        using var archive = OpenRaw(CreateRawArchive([.. frames.SelectMany(frame => frame)], header), new ArchiveReaderOptions { MaxMemoryUsage = maxMemoryUsage });
        Assert.True(TryExtractInParallel(archive, directory, 4, TestContext.Current.CancellationToken));
        for (var i = 0; i < contents.Length; i++)
        {
            Assert.Equal<byte>(contents[i], File.ReadAllBytes(Path.Combine(directory.FullPath, names[i])));
        }
    }

    // The ID has 4 bytes, and the properties are the version of the encoder (1.5), the level (3) and 2 reserved bytes
    private static byte[] ZstandardCoder => [0x24, 0x04, 0xF7, 0x11, 0x01, 0x05, 1, 5, 3, 0, 0];

    /// <summary>Creates a Zstandard frame of one raw block, without the size of its content, as an encoder that does not know it.</summary>
    private static byte[] CreateZstandardFrame(byte[] content, int windowLog)
    {
        var blockHeader = (content.Length << 3) | 1;
        return [0x28, 0xB5, 0x2F, 0xFD, 0x00, (byte)((windowLog - 10) << 3), (byte)blockHeader, (byte)(blockHeader >> 8), (byte)(blockHeader >> 16), .. content];
    }

    [Fact]
    public void Read_FileWithoutName()
    {
        // 7-Zip does not store the names of an archive created from the standard input
        using var archive = OpenFixture("no-name.7z");
        var entry = Assert.Single(archive.Entries);
        Assert.Equal("", entry.FullName);
        Assert.Equal(HelloContent, ReadAll(entry));
    }

    [Fact]
    public void Read_NameWithBackslash()
    {
        // 7-Zip writes '/' separators: a backslash is a character of the name on Linux and macOS
        using var archive = OpenFixture("backslash.7z");
        Assert.Equal(@"dir\file.txt", Assert.Single(archive.Entries).FullName);
    }

    [Theory]
    [InlineData(0x61, 0xD800, 0x62)]
    [InlineData(0xDC00)]
    [InlineData(0x61, 0xDC00, 0xD800)]
    public void Read_NameWithLoneSurrogate(params int[] codeUnits)
    {
        // Such names are valid on NTFS. The arguments of an attribute cannot contain them, as they are stored in UTF-8.
        var name = string.Concat(codeUnits.Select(codeUnit => (char)codeUnit));
        Assert.DoesNotContain('\uFFFD', name);
        using var archive = OpenRaw(CreateRawArchive([], CreateEmptyFilesHeader([name, "other"])));
        Assert.Equal([name, "other"], archive.Entries.Select(entry => entry.FullName).ToArray());
    }

    [Fact]
    public void Read_CompressedLength()
    {
        using (var archive = OpenFixture("nonsolid.7z"))
        {
            Assert.True(archive.GetEntry("hello.txt")!.CompressedLength > 0);
            Assert.Equal(0L, archive.GetEntry("empty.txt")!.CompressedLength);
        }

        using (var archive = OpenFixture("lzma2.7z"))
        {
            Assert.Equal(-1L, archive.GetEntry("hello.txt")!.CompressedLength);
        }
    }

    [Fact]
    public void Read_SolidEntriesInAnyOrder()
    {
        using var archive = OpenFixture("lzma2.7z");
        var expected = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["hello.txt"] = HelloContent,
            ["sub/data.txt"] = DataContent,
            [UnicodeName] = UnicodeContent,
        };

        // In order, in reverse order (restarts the folder), then twice the same entry
        foreach (var name in expected.Keys.Concat(expected.Keys.Reverse()).Append("sub/data.txt"))
        {
            Assert.Equal(expected[name], ReadAll(archive.GetEntry(name)!));
        }
    }

    [Fact]
    public void Read_TwoEntriesOfTheSameFolderAtOnce()
    {
        using var archive = OpenFixture("lzma2.7z");
        using var hello = archive.GetEntry("hello.txt")!.Open();
        using var data = archive.GetEntry("sub/data.txt")!.Open();
        var helloBuffer = new MemoryStream();
        var dataBuffer = new MemoryStream();
        var buffer = new byte[7];
        while (true)
        {
            var read1 = hello.Read(buffer);
            helloBuffer.Write(buffer, 0, read1);
            var read2 = data.Read(buffer);
            dataBuffer.Write(buffer, 0, read2);
            if (read1 is 0 && read2 is 0)
                break;
        }

        Assert.Equal(HelloContent, helloBuffer.ToArray());
        Assert.Equal(DataContent, dataBuffer.ToArray());
    }

    [Theory]
    [InlineData("copy.7z")]
    [InlineData("lzma.7z")]
    [InlineData("lzma2.7z")]
    [InlineData("ppmd.7z")]
    [InlineData("bzip2.7z")]
    [InlineData("deflate.7z")]
    [InlineData("deflate64.7z")]
    [InlineData("delta.7z")]
    [InlineData("nonsolid.7z")]
    [InlineData("encrypted.7z")]
    [InlineData("filter-bcj.7z")]
    [InlineData("filter-ia64.7z")]
    [InlineData("filter-riscv.7z")]
    [InlineData("swap2.7z")]
    [InlineData("swap4.7z")]
    [InlineData("bcj2.7z")]
    [InlineData("bcj2-encrypted.7z")]
    [InlineData("symlink.7z")]
    [InlineData("zstd.7z")]
    [InlineData("zstd-bcj-encrypted.7z")]
    [InlineData("zstd-large.7z")]
    public async Task ReadAsync_Fixtures(string name)
    {
        await AssertAsyncReads(File.ReadAllBytes(GetPath(name)));
    }

    [Theory]
    [InlineData(SevenZipCompressionMethod.Copy)]
    [InlineData(SevenZipCompressionMethod.Lzma)]
    [InlineData(SevenZipCompressionMethod.Lzma2)]
    [InlineData(SevenZipCompressionMethod.Ppmd)]
    [InlineData(SevenZipCompressionMethod.BZip2)]
    [InlineData(SevenZipCompressionMethod.Deflate)]
#if NET11_0_OR_GREATER
    [InlineData(SevenZipCompressionMethod.Zstandard)]
#endif
    public async Task ReadAsync_LargeEntries(SevenZipCompressionMethod method)
    {
        // Parts that do not compress, that compress a bit, and that compress a lot
        var random = Ppmd7Tests.CreateRandomData(100_000, seed: 42);
        var text = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Range(0, 5_000).Select(i => $"line {i * 7919 % 10007} of the file\n")));
        byte[] content = [.. random, .. text, .. new byte[200_000], .. random.AsSpan(0, 1000)];
        var options = new SevenZipCompressionOptions { Method = method, Level = 1, Filter = SevenZipFilter.X86, Password = Password };
        await AssertAsyncReads(CreateArchive(options, ("a.txt", text), ("b.bin", content), ("c.txt", HelloContent)));
    }

    /// <summary>Checks that the asynchronous reads of each entry never read the archive synchronously, and give the same content.</summary>
    private static async Task AssertAsyncReads(byte[] data)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var options = new ArchiveReaderOptions { Password = Password };
        using var expected = OpenRaw(data, options);
        foreach (var maxRead in new[] { 0, 1000 })
        {
            // The last entry is opened first: the content before it is skipped. Then the folder is decoded in order.
            var stream = new AsyncOnlyStream(new MemoryStream(data), maxRead);
            await using var archive = new SevenZipArchive(stream, SevenZipArchiveMode.Read, leaveOpen: false, options, compressionOptions: null);
            stream.IsAsyncOnly = true;
            foreach (var entry in archive.Entries.Reverse().Take(1).Concat(archive.Entries).Where(entry => !entry.IsDirectory))
            {
                var expectedEntry = expected.GetEntry(entry.FullName)!;
                Assert.Equal(expectedEntry.LinkTarget, await entry.GetLinkTargetAsync(cancellationToken));
                await using var content = await entry.OpenAsync(cancellationToken);
                using var actual = new MemoryStream();
                await content.CopyToAsync(actual, cancellationToken);
                Assert.Equal(ReadAll(expectedEntry), actual.ToArray());
            }

            Assert.Equal(archive.Entries.Any(entry => entry.Length > 0), stream.AsyncReadCount > 0);
        }
    }

    [Fact]
    public async Task ExtractToDirectoryAsync_ReadsTheArchiveAsynchronously()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var stream = new AsyncOnlyStream(new MemoryStream(File.ReadAllBytes(GetPath("lzma2.7z"))), maxRead: 1000);
        await using var archive = new SevenZipArchive(stream);
        stream.IsAsyncOnly = true;
        using var directory = new ExtractionDirectory();
        await archive.ExtractToDirectoryAsync(directory.FullPath, overwriteFiles: false, cancellationToken);
        Assert.Equal(HelloContent, await File.ReadAllBytesAsync(Path.Combine(directory.FullPath, "hello.txt"), cancellationToken));
    }

    [Theory]
    [InlineData(SevenZipCompressionMethod.Copy)]
    [InlineData(SevenZipCompressionMethod.Lzma)]
    [InlineData(SevenZipCompressionMethod.Lzma2)]
    [InlineData(SevenZipCompressionMethod.Ppmd)]
    [InlineData(SevenZipCompressionMethod.BZip2)]
    [InlineData(SevenZipCompressionMethod.Deflate)]
#if NET11_0_OR_GREATER
    [InlineData(SevenZipCompressionMethod.Zstandard)]
#endif
    public async Task ReadAsync_CanBeCanceledDuringARead(SevenZipCompressionMethod method)
    {
        var content = Ppmd7Tests.CreateRandomData(100_000, seed: 42);
        var data = CreateArchive(new SevenZipCompressionOptions { Method = method, Level = 1 }, ("a.bin", content), ("b.txt", HelloContent));
        var stream = new AsyncOnlyStream(new MemoryStream(data), maxRead: 0);
        using var archive = new SevenZipArchive(stream);
        stream.IsAsyncOnly = true;

        // A read of the archive that never completes, to read an entry, then to skip it
        stream.IsBlocked = true;
        using (var entryStream = await archive.Entries[0].OpenAsync(TestContext.Current.CancellationToken))
        {
            using var cancellationTokenSource = new CancellationTokenSource();
            var read = entryStream.ReadAsync(new byte[100], cancellationTokenSource.Token).AsTask();
            Assert.False(read.IsCompleted);
            await cancellationTokenSource.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read);
        }

        using (var cancellationTokenSource = new CancellationTokenSource())
        {
            var open = archive.Entries[1].OpenAsync(cancellationTokenSource.Token);
            Assert.False(open.IsCompleted);
            await cancellationTokenSource.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => open);
        }

        stream.IsBlocked = false;
        await using var result = await archive.Entries[1].OpenAsync(TestContext.Current.CancellationToken);
        using var actual = new MemoryStream();
        await result.CopyToAsync(actual, TestContext.Current.CancellationToken);
        Assert.Equal(HelloContent, actual.ToArray());
    }

    [Fact]
    public async Task ReadAsync_WrongPassword()
    {
        using var archive = OpenFixture("encrypted.7z", "wrong");
        await Assert.ThrowsAsync<ArchivePasswordException>(async () =>
        {
            // The first entry can fail when it is read, the others when the content before them is skipped
            foreach (var entry in archive.Entries.Where(entry => entry.Length > 0).Reverse())
            {
                await using var stream = await entry.OpenAsync(TestContext.Current.CancellationToken);
                await stream.CopyToAsync(Stream.Null, TestContext.Current.CancellationToken);
            }
        });
    }

    /// <summary>A stream that can refuse the synchronous reads, and block the asynchronous ones.</summary>
    private sealed class AsyncOnlyStream(MemoryStream stream, int maxRead) : Stream
    {
        public bool IsAsyncOnly { get; set; }

        public bool IsBlocked { get; set; }

        public int AsyncReadCount { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => true;

        public override bool CanWrite => false;

        public override long Length => stream.Length;

        public override long Position { get => stream.Position; set => stream.Position = value; }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (IsAsyncOnly)
                throw new InvalidOperationException("Synchronous operations are disallowed.");

            return stream.Read(buffer);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            AsyncReadCount++;
            await Task.Yield();
            if (IsBlocked)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return await stream.ReadAsync(maxRead > 0 && buffer.Length > maxRead ? buffer[..maxRead] : buffer, cancellationToken);
        }

        public override void Flush() => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => stream.Seek(offset, origin);

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public void Read_DoesNotAllocateForEachRead()
    {
        var content = Ppmd7Tests.CreateRandomData(1024 * 1024, seed: 42);
        var data = CreateArchive(new SevenZipCompressionOptions { Method = SevenZipCompressionMethod.Copy, Solid = true }, ("a.bin", content), ("b.bin", HelloContent));
        using var archive = new SevenZipArchive(new MemoryStream(data));
        using var stream = archive.Entries[0].Open();
        var buffer = new byte[100];
        Assert.Equal(100, stream.Read(buffer, 0, buffer.Length));
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++)
        {
            _ = stream.ReadByte();
            _ = stream.Read(buffer, 0, buffer.Length);
        }

        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 1000);
    }

    [Fact]
    public void Read_PpmdModelIsReused()
    {
        const int ModelSize = 8 * 1024 * 1024;
        var entries = Enumerable.Range(0, 10).Select(i => ($"{i}.txt", (byte[]?)Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat($"Content of the file {i}\n", 100 + i))))).ToArray();
        var data = CreateArchive(new SevenZipCompressionOptions { Method = SevenZipCompressionMethod.Ppmd, Solid = false, DictionarySize = ModelSize }, entries);
        using var archive = new SevenZipArchive(new MemoryStream(data));
        var before = GC.GetAllocatedBytesForCurrentThread();
        foreach (var (name, content) in entries)
        {
            Assert.Equal(content, ReadAll(archive.GetEntry(name)!));
        }

        // A decoder that is disposed before its end also gives its model back
        using (var stream = archive.Entries[3].Open())
        {
            _ = stream.ReadByte();
        }

        Assert.Equal(entries[5].Item2, ReadAll(archive.Entries[5]));
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, ModelSize, 2 * ModelSize);
    }

    [Fact]
    public void Read_Times()
    {
        using var archive = OpenFixture("times.7z");
        var hello = archive.GetEntry("hello.txt")!;
        Assert.Equal(FixtureTime, hello.LastWriteTime);
        Assert.Equal(FixtureTime, hello.LastAccessTime);
        Assert.NotNull(hello.CreationTime);
    }

    [Fact]
    public void Read_SymbolicLink()
    {
        using var archive = OpenFixture("symlink.7z");
        var link = archive.GetEntry("link")!;
        Assert.Equal("hello.txt", link.LinkTarget);
        Assert.Null(archive.GetEntry("hello.txt")!.LinkTarget);
    }

    public static TheoryData<string, uint, byte[], string?> ReparseData()
    {
        static byte[] CreateWindows(uint tag, string substituteName, string printName)
        {
            var substitute = Encoding.Unicode.GetBytes(substituteName);
            var print = Encoding.Unicode.GetBytes(printName);
            byte[] offsets = [0, 0, (byte)substitute.Length, 0, (byte)substitute.Length, 0, (byte)print.Length, 0];
            byte[] flags = tag is 0xA000000C ? [1, 0, 0, 0] : [];
            return Create(tag, [.. offsets, .. flags, .. substitute, .. print]);
        }

        static byte[] Create(uint tag, byte[] body)
        {
            var result = new byte[8 + body.Length];
            BinaryPrimitives.WriteUInt32LittleEndian(result, tag);
            BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(4), (ushort)body.Length);
            body.CopyTo(result, 8);
            return result;
        }

        const uint SymbolicLink = 0xA000000C;
        const uint MountPoint = 0xA0000003;
        const uint LinuxSymbolicLink = 0xA000001D;
        var file = CreateWindows(SymbolicLink, @"sub\target.txt", @"sub\target.txt");
        return new TheoryData<string, uint, byte[], string?>
        {
            { "file", 0x420, file, "sub/target.txt" },
            { "directory", 0x410, CreateWindows(SymbolicLink, "sub", "sub"), "sub" },
            { "absolute", 0x420, CreateWindows(SymbolicLink, @"\??\C:\dir\a.txt", @"C:\dir\a.txt"), "C:/dir/a.txt" },
            { "without-print-name", 0x420, CreateWindows(SymbolicLink, @"\??\C:\dir\a.txt", ""), "C:/dir/a.txt" },
            { "junction", 0x410, CreateWindows(MountPoint, @"\??\C:\dir", @"C:\dir"), "C:/dir" },
            { "linux", 0x420, Create(LinuxSymbolicLink, [2, 0, 0, 0, .. "sub/target.txt"u8]), "sub/target.txt" },

            // Not the data of a link
            { "without-attribute", 0x20, file, null },
            { "other-tag", 0x420, CreateWindows(0x80000013, "a", "a"), null },
            { "text", 0x420, HelloContent, null },
            { "no-name", 0x420, CreateWindows(SymbolicLink, "", ""), null },
            { "null-character", 0x420, CreateWindows(SymbolicLink, "a\0b", "a\0b"), null },
            { "truncated", 0x420, file[..^2], null },
            { "without-names", 0x420, Create(SymbolicLink, [0, 0, 2]), null },
            { "print-name-after-the-end", 0x420, Create(SymbolicLink, [0, 0, 2, 0, 2, 0, 4, 0, 1, 0, 0, 0, (byte)'a', 0, (byte)'b', 0]), "a" },
            { "names-after-the-end", 0x420, Create(SymbolicLink, [0xFF, 0xFF, 2, 0, 0xFE, 0xFF, 0xFE, 0xFF, 1, 0, 0, 0, (byte)'a', 0]), null },
            { "odd-offset", 0x420, Create(SymbolicLink, [0, 0, 1, 0, 1, 0, 2, 0, 1, 0, 0, 0, (byte)'a', 0, (byte)'b', 0]), null },
            { "linux-version", 0x420, Create(LinuxSymbolicLink, [3, 0, 0, 0, .. "sub"u8]), null },
        };
    }

    [Theory]
    [MemberData(nameof(ReparseData))]
    public async Task Read_WindowsLink(string name, uint attributes, byte[] content, string? expected)
    {
        var data = CreateRawArchive(content, [0x01, .. CreateCopyStreams(content), .. CreateFilesInfo([name], attributes), 0x00]);
        using (var archive = OpenRaw(data))
        {
            var entry = Assert.Single(archive.Entries);
            Assert.False(entry.IsDirectory);
            Assert.Equal(expected, entry.LinkTarget);

            // The content is still available
            Assert.Equal(content, ReadAll(entry));
        }

        using (var archive = OpenRaw(data))
        {
            Assert.Equal(expected, await archive.Entries[0].GetLinkTargetAsync(TestContext.Current.CancellationToken));
        }
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    public async Task ExtractToDirectory_ReparsePointsThatAreNotLinks_DecodesTheFolderOnce(bool useAsync, int maxDegreeOfParallelism)
    {
        const int Count = 30;
        var content = CreateRandomContent(500_000, seed: 1);
        using var stream = new MemoryStream();
        using (var archive = new SevenZipArchive(stream, SevenZipArchiveMode.Create, leaveOpen: true, readerOptions: null, new SevenZipCompressionOptions { Method = SevenZipCompressionMethod.Lzma2 }))
        {
            using (var entryStream = archive.CreateEntry("first.bin").Open())
            {
                entryStream.Write(content);
            }

            for (var i = 0; i < Count; i++)
            {
                var entry = archive.CreateEntry($"{i}.txt");
                entry.SetAttributes(FileAttributes.Archive | FileAttributes.ReparsePoint);
                using var entryStream = entry.Open();
                entryStream.Write(HelloContent);
            }
        }

        using var input = new ReadCountingStream(stream.ToArray());
        using var directory = new ExtractionDirectory();
        using (var archive = new SevenZipArchive(input))
        {
            var options = new ArchiveExtractionOptions { MaxDegreeOfParallelism = maxDegreeOfParallelism };
            if (useAsync)
            {
                await archive.ExtractToDirectoryAsync(directory.FullPath, options, TestContext.Current.CancellationToken);
            }
            else
            {
                archive.ExtractToDirectory(directory.FullPath, options);
            }
        }

        Assert.Equal<byte>(content, File.ReadAllBytes(Path.Combine(directory.FullPath, "first.bin")));
        for (var i = 0; i < Count; i++)
        {
            Assert.Equal(HelloContent, File.ReadAllBytes(Path.Combine(directory.FullPath, $"{i}.txt")));
        }

        Assert.InRange(input.ReadCount, content.Length, content.Length + 200_000);
    }

    [Fact]
    public void Read_ReparsePointThatIsNotALink_VerifiesTheChecksum()
    {
        var data = CreateArchive(new SevenZipCompressionOptions { Method = SevenZipCompressionMethod.Copy }, ("a.txt", HelloContent));
        using var stream = new MemoryStream();
        stream.Write(data);
        using (var archive = new SevenZipArchive(stream, SevenZipArchiveMode.Update, leaveOpen: true))
        {
            archive.Entries[0].SetAttributes(FileAttributes.ReparsePoint);
        }

        data = stream.ToArray();
        data[SevenZipConstants.SignatureHeaderSize] ^= 1;
        using (var archive = OpenRaw(data))
        {
            Assert.Throws<InvalidDataException>(() => archive.Entries[0].LinkTarget);
            Assert.Throws<InvalidDataException>(() => ReadAll(archive.Entries[0]));
        }
    }

    [Fact]
    public void Read_Encrypted()
    {
        using (var archive = OpenFixture("encrypted.7z", Password))
        {
            Assert.True(archive.GetEntry("hello.txt")!.IsEncrypted);
            AssertStandardContent(archive);
        }

        using (var archive = OpenFixture("encrypted.7z"))
        {
            // The names are not encrypted: the content is
            Assert.HasCount(6, archive.Entries);
            Assert.Throws<ArchivePasswordException>(() => ReadAll(archive.GetEntry("hello.txt")!));
        }

        using (var archive = OpenFixture("encrypted.7z", "wrong"))
        {
            Assert.Throws<ArchivePasswordException>(() => ReadAll(archive.GetEntry("hello.txt")!));
        }
    }

    [Fact]
    public void Read_EncryptedHeaders()
    {
        using (var archive = OpenFixture("encrypted-headers.7z", Password))
        {
            AssertStandardContent(archive);
        }

        Assert.Throws<ArchivePasswordException>(() => OpenFixture("encrypted-headers.7z"));
        Assert.Throws<ArchivePasswordException>(() => OpenFixture("encrypted-headers.7z", "wrong"));
    }

    [Fact]
    public void Read_EncryptedBcj2()
    {
        // 7-Zip encrypts each of the 4 packed streams of BCJ2 with its own AES coder, with the same key
        var options = new ArchiveReaderOptions { Password = Password, MaxKeyDerivationIterations = 1 << SevenZipConstants.DefaultAesCyclesPower };
        using var archive = OpenRaw(File.ReadAllBytes(GetPath("bcj2-encrypted.7z")), options);
        var entry = Assert.Single(archive.Entries);
        Assert.HasCount(4, entry.Item.Folder!.Coders.Where(coder => coder.MethodId is SevenZipMethodId.Aes));
        Assert.Equal(ExecutableContent, ReadAll(entry));
    }

    [Fact]
    public void Read_MaxKeyDerivationIterations()
    {
        const int Iterations = 1 << SevenZipConstants.DefaultAesCyclesPower;
        foreach (var name in new[] { "encrypted.7z", "encrypted-headers.7z" })
        {
            var data = File.ReadAllBytes(GetPath(name));

            // The headers and the content have the same key, which is derived once
            using (var archive = OpenRaw(data, new ArchiveReaderOptions { Password = Password, MaxKeyDerivationIterations = Iterations }))
            {
                AssertStandardContent(archive);
            }

            Assert.Throws<InvalidDataException>(() =>
            {
                using var archive = OpenRaw(data, new ArchiveReaderOptions { Password = Password, MaxKeyDerivationIterations = Iterations - 1 });
                ReadAll(archive.GetEntry("hello.txt")!);
            });
        }
    }

    [Fact]
    public void Read_MaxKeyDerivationIterations_IsSharedByTheSalts()
    {
        // 3 folders of 1 AES coder, whose keys are derived with different salts and 2^10 iterations
        byte[] streams =
        [
            0x04, 0x06, 0x00, 0x03, 0x09, 16, 16, 16, 0x00,
            0x07, 0x0B, 0x03, 0x00, 1, .. CreateAesCoder(1), 1, .. CreateAesCoder(2), 1, .. CreateAesCoder(3), 0x0C, 16, 16, 16, 0x00, 0x00,
        ];
        var data = CreateRawArchive(new byte[48], [0x01, .. streams, .. CreateFilesInfo(["a.bin", "b.bin", "c.bin"]), 0x00]);
        using (var archive = OpenRaw(data, new ArchiveReaderOptions { Password = Password, MaxKeyDerivationIterations = 3 * 1024 }))
        {
            Assert.All(archive.Entries, entry => Assert.HasCount(16, ReadAll(entry)));
            Assert.HasCount(16, ReadAll(archive.Entries[0]));
        }

        using (var archive = OpenRaw(data, new ArchiveReaderOptions { Password = Password, MaxKeyDerivationIterations = (3 * 1024) - 1 }))
        {
            Assert.HasCount(16, ReadAll(archive.Entries[0]));
            Assert.HasCount(16, ReadAll(archive.Entries[1]));
            Assert.Throws<InvalidDataException>(() => archive.Entries[2].Open());
        }
    }

    /// <summary>Creates an AES coder whose key is derived with a salt of 1 byte and 2^10 iterations.</summary>
    private static byte[] CreateAesCoder(byte salt) => [0x24, 0x06, 0xF1, 0x07, 0x01, 0x03, 0x80 | 10, 0x00, salt];

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public void Read_AFolderHasOneKey(byte salt, bool valid)
    {
        byte[] folder = [2, .. CreateAesCoder(1), .. CreateAesCoder(salt), 0, 1];
        var data = CreateRawArchive(new byte[16], [0x01, .. CreateStreams(16, folder, [16, 16]), .. CreateFilesInfo(["a.bin"]), 0x00]);
        using var archive = OpenRaw(data, new ArchiveReaderOptions { Password = Password });
        if (valid)
        {
            Assert.HasCount(16, ReadAll(archive.Entries[0]));
        }
        else
        {
            Assert.Throws<InvalidDataException>(() => archive.Entries[0].Open());
        }
    }

    [Fact]
    public void Read_LimitsAreNotReportedAsAWrongPassword()
    {
        var data = CreateArchive(new SevenZipCompressionOptions { Method = SevenZipCompressionMethod.Ppmd, DictionarySize = 64 * 1024 * 1024, Password = Password }, ("a.txt", HelloContent));
        using (var archive = OpenRaw(data, new ArchiveReaderOptions { Password = Password, MaxMemoryUsage = 16 * 1024 * 1024 }))
        {
            Assert.Throws<InvalidDataException>(() => archive.Entries[0].Open());
        }

        var encryptedHeaders = File.ReadAllBytes(GetPath("encrypted-headers.7z"));
        Assert.Throws<InvalidDataException>(() => OpenRaw(encryptedHeaders, new ArchiveReaderOptions { Password = Password, MaxEntryCount = 5 }));
        Assert.Throws<InvalidDataException>(() => OpenRaw(encryptedHeaders, new ArchiveReaderOptions { Password = Password, MaxMemoryUsage = 16 }));
        Assert.Throws<ArchivePasswordException>(() => OpenRaw(encryptedHeaders, new ArchiveReaderOptions { Password = "wrong" }));
    }

    [Theory]
    [InlineData(32)]
    [InlineData(1000)]
    [InlineData((64 * 1024) - 31)]
    [InlineData((64 * 1024) - 3)]
    [InlineData(64 * 1024)]
    [InlineData(200_001)]
    [InlineData(SevenZipSignatureScanner.MaxOffset)]
    public void Read_SelfExtractingArchive(int stubLength)
    {
        var data = CreateSelfExtractingArchive(stubLength, "lzma2.7z");
        using (var archive = OpenRaw(data))
        {
            AssertStandardContent(archive);
        }

        Assert.Equal(new ArchiveFormatInfo(ArchiveFormat.SevenZip, CompressionFormat.None), ArchiveFile.DetectFormat(new MemoryStream(data)));
        using (var archive = ArchiveFile.Open(new MemoryStream(data)))
        {
            Assert.Equal(HelloContent, ReadAll(archive.GetEntry("hello.txt")!));
        }
    }

    [Fact]
    public void Read_SelfExtractingArchive_IsSearchedInTheFirst8MiB()
    {
        // 7-Zip has the same limit
        var data = CreateSelfExtractingArchive(SevenZipSignatureScanner.MaxOffset + 1, "lzma2.7z");
        Assert.Throws<InvalidDataException>(() => OpenRaw(data));
        Assert.Equal(ArchiveFormat.Unknown, ArchiveFile.DetectFormat(new MemoryStream(data)).Format);
    }

    [Fact]
    public void Update_SelfExtractingArchive_Throws()
    {
        // The updated archive would replace the stub
        using var stream = new MemoryStream();
        stream.Write(CreateSelfExtractingArchive(1000, "lzma2.7z"));
        Assert.Throws<NotSupportedException>(() => new SevenZipArchive(stream, SevenZipArchiveMode.Update, leaveOpen: true));
        Assert.True(stream.CanRead);
    }

    /// <summary>Creates an executable stub, which contains the signature of 7z in its code, before an archive.</summary>
    private static byte[] CreateSelfExtractingArchive(int stubLength, string name)
    {
        var stub = new byte[stubLength];
        "MZ"u8.CopyTo(stub);
        SevenZipConstants.Signature.CopyTo(stub.AsSpan(10));
        SevenZipConstants.Signature.CopyTo(stub.AsSpan(stubLength - 7));
        return [.. stub, .. File.ReadAllBytes(GetPath(name))];
    }

    [Fact]
    public void Read_MultiVolume()
    {
        using (var archive = SevenZipFile.OpenRead(GetPath("volumes.7z.001")))
        {
            Assert.HasCount(2, archive.Entries);
            Assert.HasCount(2500, ReadAll(archive.GetEntry("random.bin")!));
            Assert.Equal(HelloContent, ReadAll(archive.GetEntry("hello.txt")!));
        }

        var options = new ArchiveReaderOptions
        {
            VolumeResolver = index => File.Exists(GetPath($"volumes.7z.00{index + 1}")) ? File.OpenRead(GetPath($"volumes.7z.00{index + 1}")) : null,
        };
        using (var archive = new SevenZipArchive(File.OpenRead(GetPath("volumes.7z.001")), SevenZipArchiveMode.Read, leaveOpen: false, options, compressionOptions: null))
        {
            Assert.Equal(HelloContent, ReadAll(archive.GetEntry("hello.txt")!));
        }

        // Without the other volumes, the archive is truncated
        Assert.Throws<InvalidDataException>(() => OpenFixture("volumes.7z.001"));
    }

    [Fact]
    public void Read_CorruptedCrc()
    {
        using var archive = OpenFixture("corrupt-crc.7z");
        var entry = archive.Entries.First(entry => entry.Length > 0);
        Assert.Throws<InvalidDataException>(() => ReadAll(entry));
    }

    [Fact]
    public void Read_Truncated()
    {
        Assert.Throws<InvalidDataException>(() => OpenFixture("truncated.7z"));

        var data = File.ReadAllBytes(GetPath("lzma2.7z"));
        for (var length = 0; length < data.Length; length += 7)
        {
            Assert.Throws<InvalidDataException>(() => new SevenZipArchive(new MemoryStream(data, 0, length)));
        }
    }

    [Fact]
    public void NonSeekableStream_Throws()
    {
        // The headers of a 7z archive are at its end, and its start header gives their position
        using var read = ZipTestData.CreateForwardOnlyStream(File.ReadAllBytes(GetPath("lzma2.7z")), 1000);
        Assert.Throws<ArgumentException>("stream", () => new SevenZipArchive(read));

        using var write = ZipTestData.CreateNonSeekableWriteStream(new MemoryStream());
        Assert.Throws<ArgumentException>("stream", () => new SevenZipArchive(write, SevenZipArchiveMode.Create, leaveOpen: true));
    }

    [Theory]
    [InlineData(SevenZipCompressionMethod.Copy)]
    [InlineData(SevenZipCompressionMethod.Deflate)]
    [InlineData(SevenZipCompressionMethod.Deflate64)]
#if NET11_0_OR_GREATER
    [InlineData(SevenZipCompressionMethod.Zstandard)]
#endif
    public void LargeEntry_ContentIsNotBuffered(SevenZipCompressionMethod method)
    {
        var chunk = ZipTestData.CreateLargeEntryChunk();
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.7z");
        try
        {
            // The encoder of Deflate64 rents tables that take about 19 MB, whatever the length of the entry. They are allocated
            // when the array pool does not have them, which depends on the tests that ran before.
            var maxAllocatedBytes = method is SevenZipCompressionMethod.Deflate64 ? 3 * ZipTestData.LargeEntryMaxAllocatedBytes : ZipTestData.LargeEntryMaxAllocatedBytes;
            var options = new SevenZipCompressionOptions { Method = method, Level = 1 };
            var before = GC.GetAllocatedBytesForCurrentThread();
            using (var archive = new SevenZipArchive(File.Create(path), SevenZipArchiveMode.Create, leaveOpen: false, readerOptions: null, options))
            {
                using var stream = archive.CreateEntry("large.bin").Open();
                ZipTestData.WriteLargeEntry(stream, chunk);
            }

            Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, maxAllocatedBytes);

            // The compressed entry does not fit in the allowance either
            Assert.True(new FileInfo(path).Length > maxAllocatedBytes);

            var buffer = new byte[81920];
            before = GC.GetAllocatedBytesForCurrentThread();
            using (var archive = new SevenZipArchive(File.OpenRead(path)))
            {
                using var stream = Assert.Single(archive.Entries).Open();
                var (length, crc) = ZipTestData.ReadLargeEntry(stream, buffer);
                Assert.Equal((long)ZipTestData.LargeEntryChunkLength * ZipTestData.LargeEntryChunkCount, length);
                Assert.Equal(ZipTestData.GetLargeEntryCrc(chunk), crc);
            }

            Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, ZipTestData.LargeEntryMaxAllocatedBytes);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Read_NotAnArchive()
    {
        Assert.Throws<InvalidDataException>(() => new SevenZipArchive(new MemoryStream(new byte[100])));
    }

    [Fact]
    public void Read_CorruptedStartHeader()
    {
        var data = File.ReadAllBytes(GetPath("copy.7z"));
        data[20] ^= 1;
        Assert.Throws<InvalidDataException>(() => new SevenZipArchive(new MemoryStream(data)));
    }

    [Fact]
    public void Read_UnknownCoder()
    {
        var data = CreateArchive(new SevenZipCompressionOptions { Method = SevenZipCompressionMethod.Copy, CompressHeaders = false }, ("a.txt", HelloContent));

        // The Copy coder of the folder: kFolder, 1 folder, not external, 1 coder, flags (ID of 1 byte), ID 00
        var header = GetNextHeader(data);
        var index = header.AsSpan().IndexOf((ReadOnlySpan<byte>)[0x0B, 0x01, 0x00, 0x01, 0x01, 0x00]);
        Assert.True(index >= 0);
        header[index + 5] = 0x7F;
        SetNextHeader(data, header);

        using var archive = new SevenZipArchive(new MemoryStream(data));
        var exception = Assert.Throws<NotSupportedException>(() => ReadAll(archive.Entries[0]));
        Assert.Contains("0x7F", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Read_RepeatedProperty(int property)
    {
        // The packed streams, the folders (with a CRC), and the files of the folders
        byte[] packInfo = [0x06, 0x00, 0x01, 0x09, 0x05, .. property is 0 ? (byte[])[0x09, 0x05] : [], 0x00];
        byte[] crc = [0x0A, 0x01, .. BitConverter.GetBytes(System.IO.Hashing.Crc32.HashToUInt32("Hello"u8))];
        byte[] unpackInfo = [0x07, 0x0B, 0x01, 0x00, 0x01, 0x01, 0x00, 0x0C, 0x05, .. crc, .. property is 1 ? crc : [], 0x00];
        byte[] subStreamsInfo = [0x08, 0x0A, 0x01, .. property is 2 ? (byte[])[0x0A, 0x01] : [], 0x00];
        var data = CreateRawArchive("Hello"u8, [0x01, 0x04, .. packInfo, .. unpackInfo, .. subStreamsInfo, 0x00, .. CreateFilesInfo(["a.txt"]), 0x00]);
        if (property >= 0)
        {
            Assert.Throws<InvalidDataException>(() => OpenRaw(data));
            return;
        }

        using var archive = OpenRaw(data);
        Assert.Equal("Hello"u8.ToArray(), ReadAll(archive.Entries[0]));
    }

    [Theory]
    [InlineData("0E0180", true)]
    [InlineData("0E0180 0F0180", true)]
    [InlineData("0E0180 0F0180 1901FF 190100", true)]
    [InlineData("0F00 0E0180", false)]
    [InlineData("1000 0E0180", false)]
    [InlineData("0F0180 0E0180", false)]
    [InlineData("0E0100 0F00 0E0180", false)]
    [InlineData("0E0180 0F0180 0F0180", false)]
    [InlineData("0E0180 1101 00 1101 00", false)]
    public void Read_EmptyFileProperties(string properties, bool valid)
    {
        var data = CreateRawArchive([], [0x01, 0x05, 0x01, .. Convert.FromHexString(properties.Replace(" ", "", StringComparison.Ordinal)), 0x00, 0x00]);
        if (!valid)
        {
            Assert.Throws<InvalidDataException>(() => OpenRaw(data));
            return;
        }

        using var archive = OpenRaw(data);
        Assert.Equal(!properties.Contains("0F", StringComparison.Ordinal), Assert.Single(archive.Entries).IsDirectory);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(100)]
    public void Read_CoderPropertiesAfterTheEndOfTheHeaders(byte size)
    {
        // The headers end after 1 byte of the properties of the coder
        var data = CreateRawArchive([], [0x01, 0x04, 0x07, 0x0B, 0x01, 0x00, 0x01, 0x21, 0x03, size, .. size is 1 ? (byte[])[] : [0x00]]);
        Assert.Throws<InvalidDataException>(() => OpenRaw(data));
    }

    [Fact]
    public void Read_MaxEntryCount()
    {
        var data = File.ReadAllBytes(GetPath("lzma2.7z"));
        using (var archive = OpenRaw(data, new ArchiveReaderOptions { MaxEntryCount = 6 }))
        {
            Assert.HasCount(6, archive.Entries);
        }

        var exception = Assert.Throws<InvalidDataException>(() => OpenRaw(data, new ArchiveReaderOptions { MaxEntryCount = 5 }));
        Assert.Contains("MaxEntryCount", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Read_MaxMemoryUsage_CountsTheEntries()
    {
        // A bit declares an empty file
        const int Count = 1_000_000;
        var data = CreateRawArchive([], [0x01, 0x05, .. CreateNumber(Count), 0x0E, .. CreateNumber(Count / 8), .. Enumerable.Repeat((byte)0xFF, Count / 8), 0x00, 0x00]);
        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<InvalidDataException>(() => OpenRaw(data, new ArchiveReaderOptions { MaxMemoryUsage = 16 * 1024 * 1024 }));
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 1024 * 1024);

        before = GC.GetAllocatedBytesForCurrentThread();
        using var archive = OpenRaw(data, new ArchiveReaderOptions { MaxMemoryUsage = 256L * Count });
        Assert.HasCount(Count, archive.Entries);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 256L * Count);
    }

    [Theory]
    [InlineData(false, "MaxMemoryUsage")]
    [InlineData(true, "MaxMemoryUsage")]
    [InlineData(true, "MaxEntryCount")]
    public void Read_Limits_ApplyBeforeTheStreamsAreRead(bool files, string limit)
    {
        // A byte of the headers declares a packed stream, or a file of a folder
        const int Count = 1_000_000;
        byte[] streams = files
            ? [0x06, 0x00, 0x01, 0x09, 0x00, 0x00, 0x07, 0x0B, 0x01, 0x00, 0x01, 0x01, 0x00, 0x0C, 0x00, 0x00, 0x08, 0x0D, .. CreateNumber(Count), 0x09, .. new byte[Count - 1], 0x00]
            : [0x06, 0x00, .. CreateNumber(Count), 0x09, .. new byte[Count], 0x00];
        var data = CreateRawArchive([], [0x01, 0x04, .. streams, 0x00, 0x00]);
        var options = limit is "MaxEntryCount" ? new ArchiveReaderOptions { MaxEntryCount = 1000 } : new ArchiveReaderOptions { MaxMemoryUsage = 16 * 1024 * 1024 };
        var before = GC.GetAllocatedBytesForCurrentThread();
        var exception = Assert.Throws<InvalidDataException>(() => OpenRaw(data, options));

        // The headers, and nothing for the streams
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 2 * Count);
        Assert.Contains(limit, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Read_MaxMemoryUsage_IsSharedByTheCodersOfAFolder()
    {
        // PPMd coders that read each other, with a model of 40 MiB
        const uint ModelSize = 40 * 1024 * 1024;
        byte[] coder = [0x23, 0x03, 0x04, 0x01, 0x05, 0x06, .. BitConverter.GetBytes(ModelSize)];
        var options = new ArchiveReaderOptions { MaxMemoryUsage = 64 * 1024 * 1024 };
        using (var archive = OpenRaw(CreateRawArchive(new byte[16], [0x01, .. CreateStreams(16, [1, .. coder], [16]), .. CreateFilesInfo(["a"]), 0x00]), options))
        {
            using var stream = archive.Entries[0].Open();
            Assert.NotNull(stream);
        }

        using (var archive = OpenRaw(CreateRawArchive(new byte[16], [0x01, .. CreateStreams(16, [2, .. coder, .. coder, 0, 1], [16, 16]), .. CreateFilesInfo(["a"]), 0x00]), options))
        {
            var exception = Assert.Throws<InvalidDataException>(() => archive.Entries[0].Open());
            Assert.Contains("MaxMemoryUsage", exception.Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(1024 * 1024, true)]
    [InlineData(300 * 1024 * 1024, false)]
    public void Read_InnerCoderLargerThanTheContent(int innerSize, bool valid)
    {
        // An entry of 1 byte, whose coder reads the output of an LZMA coder
        byte[] folder = [2, 0x01, 0x00, 0x23, 0x03, 0x01, 0x01, 0x05, 0x5D, 0x00, 0x10, 0x00, 0x00, 0, 1];
        var data = CreateRawArchive(new byte[100], [0x01, .. CreateStreams(100, folder, [0x01, .. CreateNumber(innerSize)]), .. CreateFilesInfo(["a"]), 0x00]);
        using var archive = OpenRaw(data);
        Assert.Equal(1L, archive.Entries[0].Length);
        if (valid)
        {
            archive.Entries[0].Open().Dispose();
        }
        else
        {
            Assert.Throws<InvalidDataException>(() => archive.Entries[0].Open());
        }
    }

    [Fact]
    public void Read_MaxMemoryUsage()
    {
        Assert.Throws<InvalidDataException>(() =>
        {
            using var archive = OpenFixture("lzma2.7z", maxMemoryUsage: 16);
            ReadAll(archive.GetEntry("hello.txt")!);
        });
    }

    [Fact]
    public void ExtractToDirectory_DecodesEachFolder()
    {
        var directory = Path.Combine(Path.GetTempPath(), "mfc-7z-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var archive = OpenFixture("lzma2.7z"))
            {
                archive.ExtractToDirectory(directory);
            }

            Assert.Equal(HelloContent, File.ReadAllBytes(Path.Combine(directory, "hello.txt")));
            Assert.Equal(DataContent, File.ReadAllBytes(Path.Combine(directory, "sub", "data.txt")));
            Assert.True(Directory.Exists(Path.Combine(directory, "emptydir")));
            Assert.Equal(FixtureTime.UtcDateTime, File.GetLastWriteTimeUtc(Path.Combine(directory, "hello.txt")));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Theory]
    [InlineData(null, 4)]
    [InlineData(null, 1000)]
    [InlineData(1024 * 1024, 4)] // Only one decoder fits
    public void ExtractInParallel(int? maxMemoryUsage, int maxDegreeOfParallelism)
    {
        var entries = new List<(string Name, byte[]? Content)> { ("dir/", null), ("dir/sub/", null), ("empty.txt", null) };
        for (var i = 0; i < 40; i++)
        {
            entries.Add(($"{(i % 3 is 0 ? "dir/sub/" : i % 3 is 1 ? "dir/" : "")}{i}.txt", Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat($"Content of the file {i}\n", (i + 1) * 100)))));
        }

        // Folders of 3 files, encrypted with a key that the threads derive once
        var data = CreateArchive(new SevenZipCompressionOptions { Method = SevenZipCompressionMethod.Ppmd, DictionarySize = 1024 * 1024, SolidFileCount = 3, Password = Password }, [.. entries]);
        var options = new ArchiveReaderOptions { Password = Password, MaxKeyDerivationIterations = 1 << SevenZipConstants.DefaultAesCyclesPower };
        if (maxMemoryUsage is { } value)
        {
            options.MaxMemoryUsage = value;
        }

        using var directory = new ExtractionDirectory();
        using var archive = OpenRaw(data, options);
        Assert.True(TryExtractInParallel(archive, directory, maxDegreeOfParallelism, TestContext.Current.CancellationToken));
        Assert.HasCount(41, Directory.GetFiles(directory.FullPath, "*", SearchOption.AllDirectories));
        foreach (var (name, content) in entries)
        {
            if (content is not null)
            {
                Assert.Equal(content, File.ReadAllBytes(Path.Combine(directory.FullPath, name)));
            }
        }

        // The archive can still be read
        Assert.Equal(entries[5].Content, ReadAll(archive.GetEntry(entries[5].Name)!));
    }

    [Theory]
    [InlineData(1000)] // The largest window is smaller than the first one
    [InlineData(65_536)]
    [InlineData(200_000)]
    [InlineData(1_048_576)]
    [InlineData(1_500_000)]
    public void LzmaDecoder_MemoryOfTheWindow(int windowSize)
    {
        var peak = LzmaDecoder.GetPeakMemoryUsage(windowSize);
        Assert.InRange(peak, windowSize, 3L * windowSize);
        foreach (var limit in new[] { windowSize, windowSize + 1, windowSize + 65_536, (windowSize + peak) / 2, peak - 1, peak, long.MaxValue })
        {
            if (limit < windowSize)
                continue;

            using var decoder = new LzmaDecoder((uint)windowSize, windowSize, limit);
            long maximum = decoder.Window.Length;
            while (decoder.WindowCapacity < windowSize)
            {
                var previous = decoder.Window.Length;
                decoder.AppendUncompressed(new byte[decoder.WindowCapacity - decoder.WindowPosition]);
                decoder.MakeRoom();
                maximum = Math.Max(maximum, previous + (long)decoder.Window.Length);
            }

            Assert.InRange(maximum, windowSize, Math.Min(limit, peak));
        }
    }

    [Theory]
    [InlineData(SevenZipCompressionMethod.Lzma, 700_000)] // One folder at a time
    [InlineData(SevenZipCompressionMethod.Lzma, 1_500_000)] // The windows of several folders fit when they do not grow
    [InlineData(SevenZipCompressionMethod.Lzma2, 1_500_000)]
    [InlineData(SevenZipCompressionMethod.Lzma2, 100_000_000)]
    public void ExtractInParallel_LzmaWindowsWithinTheMemoryLimit(SevenZipCompressionMethod method, int maxMemoryUsage)
    {
        var entries = Enumerable.Range(0, 12).Select(i => ($"{i}.bin", (byte[]?)[.. CreateRandomContent(100_000, seed: i), .. new byte[i * 45_000]])).ToArray();
        var data = CreateArchive(new SevenZipCompressionOptions { Method = method, DictionarySize = 600_000, Solid = false }, entries);
        using var directory = new ExtractionDirectory();
        using var archive = OpenRaw(data, new ArchiveReaderOptions { MaxMemoryUsage = maxMemoryUsage });
        Assert.True(TryExtractInParallel(archive, directory, 4, TestContext.Current.CancellationToken));
        foreach (var (name, content) in entries)
        {
            Assert.Equal<byte>(content!, File.ReadAllBytes(Path.Combine(directory.FullPath, name)));
        }
    }

    [Fact]
    public void ExtractInParallel_CreatesTheLinksAfterTheFiles()
    {
        // Creating a link needs a privilege on Windows
        global::Xunit.Assert.SkipWhen(OperatingSystem.IsWindows(), "The test process may not have the privilege");
        using var stream = new MemoryStream();
        using (var archive = new SevenZipArchive(stream, SevenZipArchiveMode.Create, leaveOpen: true, readerOptions: null, new SevenZipCompressionOptions { Solid = false }))
        {
            // The target of a link goes up from a directory that a later file creates
            var link = archive.CreateEntry("link");
            link.SetLinkTarget("dir/../a.txt");
            using (var target = link.Open())
            {
                target.Write("dir/../a.txt"u8);
            }

            foreach (var name in new[] { "dir/b.txt", "a.txt" })
            {
                using var content = archive.CreateEntry(name).Open();
                content.Write(HelloContent);
            }
        }

        using var directory = new ExtractionDirectory();
        using (var archive = OpenRaw(stream.ToArray()))
        {
            Assert.True(TryExtractInParallel(archive, directory, 2, TestContext.Current.CancellationToken));
        }

        Assert.Equal("dir/../a.txt", new FileInfo(Path.Combine(directory.FullPath, "link")).LinkTarget);
        Assert.Equal(HelloContent, File.ReadAllBytes(Path.Combine(directory.FullPath, "link")));
    }

    [Fact]
    public void ExtractInParallel_InvalidContent()
    {
        var entries = Enumerable.Range(0, 20).Select(i => ($"{i}.bin", (byte[]?)Ppmd7Tests.CreateRandomData(10_000, seed: i))).ToArray();
        var data = CreateArchive(new SevenZipCompressionOptions { Method = SevenZipCompressionMethod.Copy, Solid = false }, entries);
        data[32 + (10_000 * 7) + 5000] ^= 1;
        using var directory = new ExtractionDirectory();
        using var archive = OpenRaw(data);
        Assert.Throws<InvalidDataException>(() => TryExtractInParallel(archive, directory, 4, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void ExtractInParallel_Canceled()
    {
        var entries = Enumerable.Range(0, 20).Select(i => ($"{i}.txt", (byte[]?)HelloContent)).ToArray();
        using var archive = OpenRaw(CreateArchive(new SevenZipCompressionOptions { Solid = false }, entries));
        using var directory = new ExtractionDirectory();
        Assert.ThrowsAny<OperationCanceledException>(() => TryExtractInParallel(archive, directory, 4, new CancellationToken(canceled: true)));
        Assert.Empty(Directory.GetFiles(directory.FullPath));
    }

    [Theory]
    [InlineData(true, 4, "a.txt", "b.txt")]
    [InlineData(false, 1, "a.txt", "b.txt")]
    [InlineData(false, 4, "a.txt")]
    [InlineData(false, 4, "a.txt", "b.txt", "A.txt")]
    [InlineData(false, 4, "a.txt", "./a.txt")]
    [InlineData(false, 4, "a.txt", "dir/../a.txt")]
    [InlineData(false, 4, "a.txt", "dir//a.txt")]
    public void ExtractInParallel_WhenThePathsAreDifferent(bool expected, int maxDegreeOfParallelism, params string[] names)
    {
        var data = CreateArchive(new SevenZipCompressionOptions { Solid = false }, [.. names.Select(name => (name, (byte[]?)HelloContent))]);
        using var directory = new ExtractionDirectory();
        using var archive = OpenRaw(data);
        Assert.Equal(expected, TryExtractInParallel(archive, directory, maxDegreeOfParallelism, TestContext.Current.CancellationToken));

        // Nothing is written when the caller must extract the entries
        Assert.HasCount(expected ? names.Length : 0, Directory.GetFileSystemEntries(directory.FullPath));
    }

    [Theory]
    [InlineData("\u00E9.txt", "e\u0301.txt")]
    [InlineData("\u00C9.txt", "e\u0301.txt")]
    [InlineData("stra\u00DFe.txt", "STRASSE.txt")]
    [InlineData("\uFB01.txt", "fi.txt")]
    public void ExtractToDirectory_MaxDegreeOfParallelism_KeepsTheLastOfTheEntriesOfAFile(string first, string second)
    {
        // The file system of macOS has a single file for the two names
        var data = CreateArchive(new SevenZipCompressionOptions { Solid = false }, (first, HelloContent), (second, DataContent));
        using var directory = new ExtractionDirectory();
        using var archive = OpenRaw(data);
        Assert.Equal(!OperatingSystem.IsMacOS(), TryExtractInParallel(archive, directory, 4, TestContext.Current.CancellationToken));

        archive.ExtractToDirectory(directory.FullPath, new ArchiveExtractionOptions { MaxDegreeOfParallelism = 4, OverwriteFiles = true });
        Assert.Equal(DataContent, File.ReadAllBytes(Path.Combine(directory.FullPath, second)));
    }

    [Fact]
    public void ExtractToDirectory_MaxDegreeOfParallelism()
    {
        var time = new DateTimeOffset(2020, 1, 2, 3, 4, 5, TimeSpan.Zero);
        using var stream = new MemoryStream();
        using (var archive = new SevenZipArchive(stream, SevenZipArchiveMode.Create, leaveOpen: true, readerOptions: null, new SevenZipCompressionOptions { Solid = false }))
        {
            archive.CreateEntry("dir/").SetLastWriteTime(time);
            for (var i = 0; i < 20; i++)
            {
                using var content = archive.CreateEntry($"dir/{i}.txt").Open();
                content.Write(HelloContent);
            }
        }

        using (var archive = OpenRaw(stream.ToArray()))
        using (var directory = new ExtractionDirectory())
        {
            archive.ExtractToDirectory(directory.FullPath, new ArchiveExtractionOptions { MaxDegreeOfParallelism = 4, MaxEntryCount = 21, MaxTotalSize = 20 * HelloContent.Length });
            for (var i = 0; i < 20; i++)
            {
                Assert.Equal(HelloContent, File.ReadAllBytes(Path.Combine(directory.FullPath, "dir", $"{i}.txt")));
            }

            Assert.Equal(time.UtcDateTime, Directory.GetLastWriteTimeUtc(Path.Combine(directory.FullPath, "dir")));
        }

        // The limits apply to all the threads together
        foreach (var options in new[]
        {
            new ArchiveExtractionOptions { MaxDegreeOfParallelism = 4, MaxTotalSize = (20 * HelloContent.Length) - 1 },
            new ArchiveExtractionOptions { MaxDegreeOfParallelism = 4, MaxEntryCount = 20 },
        })
        {
            using var archive = OpenRaw(stream.ToArray());
            using var directory = new ExtractionDirectory();
            Assert.Throws<InvalidDataException>(() => archive.ExtractToDirectory(directory.FullPath, options));
        }
    }

    [Fact]
    public void ExtractToDirectory_EntryPathSelector_IgnoresTheDegreeOfParallelism()
    {
        // The two entries write the same file: the last one stays
        var data = CreateArchive(new SevenZipCompressionOptions { Solid = false }, ("a.txt", HelloContent), ("b.txt", DataContent));
        using var archive = OpenRaw(data);
        using var directory = new ExtractionDirectory();
        archive.ExtractToDirectory(directory.FullPath, new ArchiveExtractionOptions { MaxDegreeOfParallelism = 4, OverwriteFiles = true, EntryPathSelector = _ => "same.txt" });
        Assert.Equal(DataContent, File.ReadAllBytes(Path.Combine(directory.FullPath, "same.txt")));
    }

    private static bool TryExtractInParallel(SevenZipArchive archive, ExtractionDirectory directory, int maxDegreeOfParallelism, CancellationToken cancellationToken)
    {
        var extractor = new ArchiveExtractor(directory.FullPath, new ArchiveExtractionOptions(), archive.Format);
        return archive.TryExtractInParallel(extractor, maxDegreeOfParallelism, cancellationToken);
    }

    private sealed class ExtractionDirectory : IDisposable
    {
        public string FullPath { get; } = Directory.CreateTempSubdirectory("mfc-7z-").FullName;

        public void Dispose() => Directory.Delete(FullPath, recursive: true);
    }

    private sealed class ReadCountingStream(byte[] data) : MemoryStream(data, writable: false)
    {
        private long _readCount;

        public long ReadCount => Interlocked.Read(ref _readCount);

        // The other methods call this one in a class derived from MemoryStream
        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = base.Read(buffer, offset, count);
            Interlocked.Add(ref _readCount, read);
            return read;
        }
    }

    private static SevenZipArchive OpenRaw(byte[] data, ArchiveReaderOptions? options = null) => new(new MemoryStream(data), SevenZipArchiveMode.Read, leaveOpen: false, options, compressionOptions: null);

    /// <summary>Creates an archive from its packed streams and its headers, with valid CRCs in the signature header.</summary>
    private static byte[] CreateRawArchive(ReadOnlySpan<byte> packedStreams, byte[] header)
    {
        var result = new byte[SevenZipConstants.SignatureHeaderSize + packedStreams.Length + header.Length];
        SevenZipConstants.Signature.CopyTo(result);
        result[7] = 4;
        BinaryPrimitives.WriteInt64LittleEndian(result.AsSpan(12), packedStreams.Length);
        BinaryPrimitives.WriteInt64LittleEndian(result.AsSpan(20), header.Length);
        packedStreams.CopyTo(result.AsSpan(SevenZipConstants.SignatureHeaderSize));
        SetNextHeader(result, header);
        return result;
    }

    /// <summary>Writes a number of the headers in 5 bytes.</summary>
    private static byte[] CreateNumber(int value) => [0xF0, .. BitConverter.GetBytes(value)];

    /// <summary>Creates the MainStreamsInfo property of an archive that has one folder and one packed stream (of less than 128 bytes).</summary>
    private static byte[] CreateStreams(byte packedLength, byte[] folder, byte[] unpackSizes)
    {
        return [0x04, 0x06, 0x00, 0x01, 0x09, packedLength, 0x00, 0x07, 0x0B, 0x01, 0x00, .. folder, 0x0C, .. unpackSizes, 0x00, 0x00];
    }

    /// <summary>Creates the MainStreamsInfo property of an archive that has a packed stream and a file for each folder.</summary>
    /// <param name="packedLengths">The length of the packed stream of each folder.</param>
    /// <param name="folders">The coders of each folder.</param>
    /// <param name="unpackSizes">The lengths of the outputs of the coders of each folder.</param>
    private static byte[] CreateStreams(int[] packedLengths, byte[][] folders, int[][] unpackSizes)
    {
        return
        [
            0x04,
            0x06, 0x00, (byte)packedLengths.Length, 0x09, .. packedLengths.SelectMany(CreateNumber), 0x00,
            0x07, 0x0B, (byte)folders.Length, 0x00, .. folders.SelectMany(folder => folder), 0x0C, .. unpackSizes.SelectMany(sizes => sizes).SelectMany(CreateNumber), 0x00,
            0x00,
        ];
    }

    private static byte[] CreateCopyStreams(byte[] content)
    {
        var size = CreateNumber(content.Length);
        return [0x04, 0x06, 0x00, 0x01, 0x09, .. size, 0x00, 0x07, 0x0B, 0x01, 0x00, 0x01, 0x01, 0x00, 0x0C, .. size, 0x00, 0x00];
    }

    /// <summary>Creates the FilesInfo property of files that have content.</summary>
    private static byte[] CreateFilesInfo(string[] names, uint? attributes = null)
    {
        byte[] attributesProperty = attributes is { } value ? [0x15, 0x06, 0x01, 0x00, .. BitConverter.GetBytes(value)] : [];
        return [0x05, (byte)names.Length, .. CreateNames(names), .. attributesProperty, 0x00];
    }

    private static byte[] CreateEmptyFilesHeader(string[] names) => [0x01, 0x05, (byte)names.Length, 0x0E, 0x01, 0xFF, 0x0F, 0x01, 0xFF, .. CreateNames(names), 0x00, 0x00];

    private static byte[] CreateNames(string[] names)
    {
        // Encoding.Unicode would replace the lone surrogates
        var bytes = string.Concat(names.Select(name => name + "\0")).SelectMany(c => new[] { (byte)c, (byte)(c >> 8) }).ToArray();
        return [0x11, (byte)(bytes.Length + 1), 0x00, .. bytes];
    }

    internal static byte[] GetNextHeader(byte[] archive)
    {
        var offset = BinaryPrimitives.ReadInt64LittleEndian(archive.AsSpan(12));
        var size = BinaryPrimitives.ReadInt64LittleEndian(archive.AsSpan(20));
        return archive.AsSpan((int)(32 + offset), (int)size).ToArray();
    }

    internal static void SetNextHeader(byte[] archive, byte[] header)
    {
        var offset = BinaryPrimitives.ReadInt64LittleEndian(archive.AsSpan(12));
        header.CopyTo(archive.AsSpan((int)(32 + offset)));
        BinaryPrimitives.WriteUInt32LittleEndian(archive.AsSpan(28), System.IO.Hashing.Crc32.HashToUInt32(header));
        BinaryPrimitives.WriteUInt32LittleEndian(archive.AsSpan(8), System.IO.Hashing.Crc32.HashToUInt32(archive.AsSpan(12, 20)));
    }

    internal static byte[] CreateArchive(SevenZipCompressionOptions options, params (string Name, byte[]? Content)[] entries)
    {
        using var stream = new MemoryStream();
        using (var archive = new SevenZipArchive(stream, SevenZipArchiveMode.Create, leaveOpen: true, readerOptions: null, options))
        {
            foreach (var (name, content) in entries)
            {
                var entry = archive.CreateEntry(name);
                if (content is not null)
                {
                    using var entryStream = entry.Open();
                    entryStream.Write(content);
                }
            }
        }

        return stream.ToArray();
    }

    public static TheoryData<SevenZipCompressionMethod, bool, bool, SevenZipFilter> RoundTripData()
    {
        var data = new TheoryData<SevenZipCompressionMethod, bool, bool, SevenZipFilter>();
        foreach (var method in Enum.GetValues<SevenZipCompressionMethod>())
        {
#if !NET11_0_OR_GREATER
            if (method is SevenZipCompressionMethod.Zstandard)
                continue;
#endif

            foreach (var solid in new[] { true, false })
            {
                foreach (var encrypted in new[] { false, true })
                {
                    data.Add(method, solid, encrypted, SevenZipFilter.Auto);
                }
            }

            data.Add(method, false, true, SevenZipFilter.None);
        }

        foreach (var filter in Enum.GetValues<SevenZipFilter>())
        {
            data.Add(SevenZipCompressionMethod.Lzma2, true, false, filter);
            data.Add(SevenZipCompressionMethod.Copy, false, true, filter);
#if NET11_0_OR_GREATER
            data.Add(SevenZipCompressionMethod.Zstandard, true, false, filter);
#endif
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(RoundTripData))]
    public void RoundTrip(SevenZipCompressionMethod method, bool solid, bool encrypted, SevenZipFilter filter)
    {
        var options = new SevenZipCompressionOptions
        {
            Method = method,
            Solid = solid,
            Filter = filter,
            Password = encrypted ? Password : null,
            Level = 1,
        };

        RoundTripCore(options, encrypted ? Password : null);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    public void RoundTrip_DeflateLevels(int level)
    {
        RoundTripCore(new SevenZipCompressionOptions { Method = SevenZipCompressionMethod.Deflate, Level = level }, password: null);
        RoundTripCore(new SevenZipCompressionOptions { Method = SevenZipCompressionMethod.Deflate64, Level = level }, password: null);
        RoundTripCore(new SevenZipCompressionOptions { Filter = SevenZipFilter.Bcj2, Level = level }, password: null);
    }

#if NET11_0_OR_GREATER
    [Fact]
    public void Create_Zstandard()
    {
        #region SevenZipArchive_Zstandard
        // Needs .NET 11 or later. The official 7-Zip cannot extract this archive.
        var options = new SevenZipCompressionOptions { Method = SevenZipCompressionMethod.Zstandard };

        using var stream = new MemoryStream();
        using (var archive = new SevenZipArchive(stream, SevenZipArchiveMode.Create, leaveOpen: true, readerOptions: null, options))
        {
            using var writer = new StreamWriter(archive.CreateEntry("hello.txt").Open());
            writer.Write("Hello from 7z");
        }

        stream.Position = 0;
        using (var archive = new SevenZipArchive(stream))
        {
            using var reader = new StreamReader(archive.Entries[0].Open());
            Assert.Equal("Hello from 7z", reader.ReadToEnd());
        }
        #endregion
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 3)]
    [InlineData(4, 5)]
    [InlineData(5, 7)]
    [InlineData(6, 9)]
    [InlineData(7, 12)]
    [InlineData(8, 16)]
    [InlineData(9, 19)]
    public void RoundTrip_ZstandardLevels(int level, int zstandardLevel)
    {
        var options = new SevenZipCompressionOptions { Method = SevenZipCompressionMethod.Zstandard, Level = level };
        RoundTripCore(options, password: null);

        using var archive = OpenRaw(CreateArchive(options, ("a.txt", DataContent)));
        var coder = Assert.Single(archive.GetEntry("a.txt")!.Item.Folder!.Coders);
        Assert.Equal(SevenZipMethodId.Zstandard, coder.MethodId);
        Assert.Equal<byte>([1, 5, (byte)zstandardLevel, 0, 0], coder.Properties);
    }

    [Theory]
    [InlineData(1, null, null, 19)]
    [InlineData(5, null, null, 21)]
    [InlineData(9, null, null, 23)]
    [InlineData(5, 4096, null, 12)]
    [InlineData(5, 4097, null, 13)]
    [InlineData(5, 64 * 1024 * 1024, null, 26)]
    [InlineData(5, 1 << 30, null, 30)]
    [InlineData(5, null, 0L, 10)]
    [InlineData(5, null, 1L, 10)]
    [InlineData(5, null, 1024L, 10)]
    [InlineData(5, null, 1025L, 11)]
    [InlineData(5, null, long.MaxValue, 21)]
    [InlineData(5, 1 << 30, 100_000L, 17)]
    public void Create_Zstandard_WindowSize(int level, int? dictionarySize, long? contentLength, int expected)
    {
        Assert.Equal(expected, SevenZipCoders.GetZstandardParameters(level, dictionarySize, contentLength).WindowLog);
    }

    [Fact]
    public void Create_Zstandard_DictionarySizeIsTheWindowOfTheFrame()
    {
        // The second half repeats the first one, which only a window that holds it can use
        var half = CreateRandomContent(1_000_000, seed: 3);
        byte[] content = [.. half, .. half];
        var small = CreateArchive(new SevenZipCompressionOptions { Method = SevenZipCompressionMethod.Zstandard, DictionarySize = 64 * 1024 }, ("a.bin", content));
        var large = CreateArchive(new SevenZipCompressionOptions { Method = SevenZipCompressionMethod.Zstandard, DictionarySize = 2 * 1024 * 1024 }, ("a.bin", content));
        Assert.HasCountGreaterThan(1_900_000, small);
        Assert.HasCountLessThan(1_100_000, large);

        // A reader with little memory reads the small window only
        var readerOptions = new ArchiveReaderOptions { MaxMemoryUsage = 1024 * 1024 };
        using (var archive = new SevenZipArchive(new MemoryStream(small), SevenZipArchiveMode.Read, leaveOpen: false, readerOptions, compressionOptions: null))
        {
            Assert.Equal(content, ReadAll(archive.GetEntry("a.bin")!));
        }

        using (var archive = new SevenZipArchive(new MemoryStream(large), SevenZipArchiveMode.Read, leaveOpen: false, readerOptions, compressionOptions: null))
        {
            Assert.Throws<InvalidDataException>(() => ReadAll(archive.GetEntry("a.bin")!));
        }
    }

    [Fact]
    public void Update_Zstandard()
    {
        var options = new SevenZipCompressionOptions { Method = SevenZipCompressionMethod.Zstandard };
        using var stream = CreateExpandableStream(CreateArchive(options, ("a.txt", HelloContent), ("b.txt", DataContent)));

        // The solid folder is compressed again without the deleted entry
        using (var archive = OpenUpdate(stream, readerPassword: null, options))
        {
            archive.GetEntry("a.txt")!.Delete();
            using var content = archive.CreateEntry("c.exe").Open();
            content.Write(ExecutableContent);
        }

        using var updated = OpenRaw(stream.ToArray());
        Assert.Equal(["b.txt", "c.exe"], updated.Entries.Select(entry => entry.FullName).ToArray());
        Assert.Equal(DataContent, ReadAll(updated.GetEntry("b.txt")!));
        Assert.Equal(ExecutableContent, ReadAll(updated.GetEntry("c.exe")!));
        Assert.All(updated.Entries, entry => Assert.Contains(entry.Item.Folder!.Coders, coder => coder.MethodId is SevenZipMethodId.Zstandard));
    }
#else
    [Fact]
    public void Create_Zstandard_NotSupportedBeforeNet11()
    {
        var options = new SevenZipCompressionOptions { Method = SevenZipCompressionMethod.Zstandard };
        using var stream = new MemoryStream([1, 2, 3]);
        Assert.Throws<NotSupportedException>(() => new SevenZipArchive(stream, SevenZipArchiveMode.Create, leaveOpen: true, readerOptions: null, options));
        Assert.Equal<byte>([1, 2, 3], stream.ToArray());

        // Level 0 stores the data whatever the method
        options.Level = 0;
        using var archive = OpenRaw(CreateArchive(options, ("a.txt", HelloContent)));
        Assert.Equal(HelloContent, ReadAll(archive.GetEntry("a.txt")!));
    }
#endif

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Create_Bcj2(bool encrypted)
    {
        var options = new SevenZipCompressionOptions { Filters = [SevenZipFilter.Delta, SevenZipFilter.Bcj2], Method = SevenZipCompressionMethod.Lzma, Password = encrypted ? Password : null };
        options.Filters = encrypted ? options.Filters : [SevenZipFilter.Bcj2];
        var data = CreateArchive(options, ("a.exe", ExecutableContent), ("b.txt", HelloContent));
        using var archive = OpenRaw(data, new ArchiveReaderOptions { Password = Password, MaxKeyDerivationIterations = 1 << SevenZipConstants.DefaultAesCyclesPower });
        Assert.Equal(ExecutableContent, ReadAll(archive.GetEntry("a.exe")!));
        Assert.Equal(HelloContent, ReadAll(archive.GetEntry("b.txt")!));
        var folder = archive.Entries[0].Item.Folder!;
        Assert.HasCount(4, folder.PackSizes);
        if (encrypted)
        {
            // Each packed stream has its own IV, and they all have the same key
            var aesCoders = folder.Coders.Where(coder => coder.MethodId is SevenZipMethodId.Aes).ToArray();
            Assert.HasCount(4, aesCoders);
            Assert.HasCount(4, aesCoders.Select(coder => Convert.ToHexString(coder.Properties)).Distinct(StringComparer.Ordinal));
            Assert.Equal(SevenZipMethodId.Delta, folder.Coders[^1].MethodId);
        }
        else
        {
            // The only layout that the decoder of the LZMA SDK reads
            Assert.Equal<ulong>([SevenZipMethodId.Lzma, SevenZipMethodId.Lzma, SevenZipMethodId.Lzma, SevenZipMethodId.Bcj2], folder.Coders.Select(coder => coder.MethodId).ToArray());
            Assert.Equal<int>([2, 6, 1, 0], folder.PackedStreams);
            Assert.Equal([(3, 2), (4, 1), (5, 0)], folder.BindPairs.Select(pair => (pair.InIndex, pair.OutIndex)).Order().ToArray());
        }

        // An update copies the folder as it is
        using var stream = new MemoryStream();
        stream.Write(data);
        using (var update = new SevenZipArchive(stream, SevenZipArchiveMode.Update, leaveOpen: true, new ArchiveReaderOptions { Password = Password }, options))
        {
            using var content = update.CreateEntry("c.exe").Open();
            content.Write(ExecutableContent);
        }

        using var updated = OpenRaw(stream.ToArray(), new ArchiveReaderOptions { Password = Password });
        Assert.Equal(ExecutableContent, ReadAll(updated.GetEntry("a.exe")!));
        Assert.Equal(ExecutableContent, ReadAll(updated.GetEntry("c.exe")!));
    }

    [Theory]
    [InlineData(SevenZipCompressionMethod.Lzma2, 1, false)]
    [InlineData(SevenZipCompressionMethod.Lzma2, 5, false)]
    [InlineData(SevenZipCompressionMethod.Lzma2, 7, false)]
    [InlineData(SevenZipCompressionMethod.Lzma2, 8, true)]
    [InlineData(SevenZipCompressionMethod.Lzma2, 9, true)]
    [InlineData(SevenZipCompressionMethod.Lzma, 9, true)]
    [InlineData(SevenZipCompressionMethod.Ppmd, 9, true)]
    [InlineData(SevenZipCompressionMethod.BZip2, 9, true)]
    [InlineData(SevenZipCompressionMethod.Deflate, 9, true)]
    [InlineData(SevenZipCompressionMethod.Deflate64, 9, true)]
#if NET11_0_OR_GREATER
    [InlineData(SevenZipCompressionMethod.Zstandard, 7, false)]
    [InlineData(SevenZipCompressionMethod.Zstandard, 9, true)]
#endif
    public void Create_AutoFilter(SevenZipCompressionMethod method, int level, bool usesBcj2)
    {
        ulong[] filters = [SevenZipMethodId.X86, SevenZipMethodId.Bcj2];
        var options = new SevenZipCompressionOptions { Method = method, Level = level };
        var data = CreateArchive(options, ("a.txt", DataContent), ("b.exe", ExecutableContent), ("c.DLL", ExecutableContent));
        using var archive = OpenRaw(data);
        Assert.Equal(DataContent, ReadAll(archive.GetEntry("a.txt")!));
        Assert.Equal(ExecutableContent, ReadAll(archive.GetEntry("b.exe")!));
        Assert.Equal(ExecutableContent, ReadAll(archive.GetEntry("c.DLL")!));

        var folder = archive.GetEntry("b.exe")!.Item.Folder!;
        Assert.Same(folder, archive.GetEntry("c.DLL")!.Item.Folder);
        Assert.Equal<ulong>([usesBcj2 ? SevenZipMethodId.Bcj2 : SevenZipMethodId.X86], folder.Coders.Select(coder => coder.MethodId).Where(id => filters.Contains(id)).ToArray());
        Assert.DoesNotContain(archive.GetEntry("a.txt")!.Item.Folder!.Coders, coder => filters.Contains(coder.MethodId));
    }

    [Theory]
    [InlineData(0, SevenZipCompressionMethod.Lzma2)]
    [InlineData(9, SevenZipCompressionMethod.Copy)]
    public void Create_AutoFilter_StoredContentHasNoFilter(int level, SevenZipCompressionMethod method)
    {
        var data = CreateArchive(new SevenZipCompressionOptions { Method = method, Level = level }, ("a.exe", ExecutableContent));
        using var archive = OpenRaw(data);
        Assert.Equal(ExecutableContent, ReadAll(archive.GetEntry("a.exe")!));
        Assert.Equal<ulong>([SevenZipMethodId.Copy], archive.GetEntry("a.exe")!.Item.Folder!.Coders.Select(coder => coder.MethodId).ToArray());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void RoundTrip_Headers(bool compressHeaders, bool encryptHeaders)
    {
        var options = new SevenZipCompressionOptions
        {
            CompressHeaders = compressHeaders,
            EncryptHeaders = encryptHeaders,
            Password = encryptHeaders ? Password : null,
            Method = SevenZipCompressionMethod.Deflate,
        };

        var data = RoundTripCore(options, options.Password);
        if (encryptHeaders)
        {
            Assert.Throws<ArchivePasswordException>(() => new SevenZipArchive(new MemoryStream(data)));
            Assert.True(data.AsSpan().IndexOf(Encoding.Unicode.GetBytes("binary.bin")) < 0);
        }
    }

    [Fact]
    public void RoundTrip_SolidLimits()
    {
        var entries = Enumerable.Range(0, 10).Select(i => ($"file{i}.txt", (byte[]?)Encoding.ASCII.GetBytes(new string((char)('a' + i), 100 + i)))).ToArray();
        foreach (var options in new[]
        {
            new SevenZipCompressionOptions { Method = SevenZipCompressionMethod.Deflate, SolidFileCount = 3 },
            new SevenZipCompressionOptions { Method = SevenZipCompressionMethod.Deflate, SolidBlockSize = 250 },
            new SevenZipCompressionOptions { Method = SevenZipCompressionMethod.Deflate, Solid = false },
        })
        {
            var data = CreateArchive(options, entries);
            using var archive = new SevenZipArchive(new MemoryStream(data));
            Assert.HasCount(10, archive.Entries);
            foreach (var (name, content) in entries)
            {
                Assert.Equal(content, ReadAll(archive.GetEntry(name)!));
            }

            var folders = archive.Entries.Count(entry => entry.CompressedLength > 0);
            if (!options.Solid)
            {
                Assert.Equal(10, folders);
            }
        }
    }

    private static byte[] RoundTripCore(SevenZipCompressionOptions options, string? password)
    {
#pragma warning disable CA5394 // Reproducible test data, not a secret
        var random = new Random(42);
        var binary = new byte[100_000];
        random.NextBytes(binary.AsSpan(0, 50_000));
#pragma warning restore CA5394
        var times = new DateTimeOffset(2020, 1, 2, 3, 4, 5, 678, TimeSpan.Zero).AddTicks(9);

        using var stream = new MemoryStream();
        using (var archive = new SevenZipArchive(stream, SevenZipArchiveMode.Create, leaveOpen: true, readerOptions: null, options))
        {
            archive.CreateEntry("dir/");
            var text = archive.CreateEntry("dir/text.txt");
            text.SetLastWriteTime(times);
            text.SetCreationTime(times.AddDays(-1));
            text.SetLastAccessTime(times.AddDays(1));
            text.SetAttributes(FileAttributes.ReadOnly | FileAttributes.Archive);
            text.SetUnixFileMode(UnixFileMode.UserRead | UnixFileMode.UserExecute);
            using (var content = text.Open())
            {
                content.Write(DataContent);
            }

            archive.CreateEntry("empty.txt");
            using (var content = archive.CreateEntry(UnicodeName).Open())
            {
                content.Write(UnicodeContent);
            }

            using (var content = archive.CreateEntry("app.exe").Open())
            {
                content.Write(ExecutableContent);
            }

            using (var content = archive.CreateEntry("binary.bin").Open())
            {
                // Several writes of various sizes
                for (var i = 0; i < binary.Length; i += 7919)
                {
                    content.Write(binary.AsSpan(i, Math.Min(7919, binary.Length - i)));
                }
            }

            archive.CreateEntry("empty-dir/");
        }

        var data = stream.ToArray();
        using (var archive = new SevenZipArchive(new MemoryStream(data), SevenZipArchiveMode.Read, leaveOpen: false, new ArchiveReaderOptions { Password = password }, compressionOptions: null))
        {
            Assert.Equal(["dir/", "dir/text.txt", "empty.txt", UnicodeName, "app.exe", "binary.bin", "empty-dir/"], archive.Entries.Select(entry => entry.FullName).ToArray());
            var text = archive.GetEntry("dir/text.txt")!;
            Assert.Equal(DataContent, ReadAll(text));
            Assert.Equal(times, text.LastWriteTime);
            Assert.Equal(times.AddDays(-1), text.CreationTime);
            Assert.Equal(times.AddDays(1), text.LastAccessTime);
            Assert.Equal(FileAttributes.ReadOnly | FileAttributes.Archive, text.Attributes);
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserExecute, text.UnixFileMode);
            Assert.Equal(password is not null, text.IsEncrypted);
            Assert.Equal(UnicodeContent, ReadAll(archive.GetEntry(UnicodeName)!));
            Assert.Equal(ExecutableContent, ReadAll(archive.GetEntry("app.exe")!));
            Assert.Equal(binary, ReadAll(archive.GetEntry("binary.bin")!));
            Assert.Empty(ReadAll(archive.GetEntry("empty.txt")!));
            Assert.False(archive.GetEntry("empty.txt")!.IsDirectory);
            Assert.True(archive.GetEntry("dir/")!.IsDirectory);
            Assert.True(archive.GetEntry("empty-dir/")!.IsDirectory);
            Assert.Equal(FileAttributes.Directory, archive.GetEntry("empty-dir/")!.Attributes);
        }

        return data;
    }

    [Fact]
    public void Create_EmptyArchive()
    {
        var data = CreateArchive(new SevenZipCompressionOptions());
        Assert.HasCount(32, data);
        using var archive = new SevenZipArchive(new MemoryStream(data));
        Assert.Empty(archive.Entries);
    }

    [Fact]
    public void Create_OneEntryAtATime()
    {
        using var archive = new SevenZipArchive(new MemoryStream(), SevenZipArchiveMode.Create);
        var first = archive.CreateEntry("a.txt");
        using var stream = first.Open();
        Assert.Throws<IOException>(() => first.Open());
        Assert.Throws<InvalidOperationException>(() => archive.CreateEntry("b.txt").Open());
        Assert.Throws<InvalidOperationException>(() => archive.CreateEntry("dir/").Open());
        Assert.Throws<NotSupportedException>(first.Delete);
    }

    [Fact]
    public void Create_EntriesWrittenOutOfOrder()
    {
        using var stream = new MemoryStream();
        using (var archive = new SevenZipArchive(stream, SevenZipArchiveMode.Create, leaveOpen: true, readerOptions: null, new SevenZipCompressionOptions { Method = SevenZipCompressionMethod.Deflate }))
        {
            var a = archive.CreateEntry("a.txt");
            var b = archive.CreateEntry("b.txt");
            using (var content = b.Open())
            {
                content.Write(DataContent);
            }

            using (var content = a.Open())
            {
                content.Write(HelloContent);
            }
        }

        stream.Position = 0;
        using var result = new SevenZipArchive(stream);
        Assert.Equal(HelloContent, ReadAll(result.GetEntry("a.txt")!));
        Assert.Equal(DataContent, ReadAll(result.GetEntry("b.txt")!));
    }

#pragma warning disable CA5394 // Reproducible test data, not a secret
    private static byte[] CreateRandomContent(int length, int seed)
    {
        var result = new byte[length];
        new Random(seed).NextBytes(result);
        return result;
    }
#pragma warning restore CA5394

    private static async Task DisposeAsync(IAsyncDisposable value, bool async)
    {
        if (async)
        {
            await value.DisposeAsync();
        }
        else
        {
            ((IDisposable)value).Dispose();
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Create_FailedWrite_TheArchiveIsNotCompleted(bool async, bool solid)
    {
        var content = CreateRandomContent(150_000, seed: 1);
        var options = new SevenZipCompressionOptions { Level = 1, Solid = solid, Password = solid ? Password : null };
        var failures = 0;
        while (true)
        {
            using var stream = new SevenZipTestStream { WritesBeforeFailure = failures };
            using var archive = new SevenZipArchive(stream, SevenZipArchiveMode.Create, leaveOpen: true, readerOptions: null, options);
            foreach (var name in new[] { "a", "b", "c" })
            {
                try
                {
                    var hadFailed = stream.HasFailed;
                    var entryStream = archive.CreateEntry(name).Open();
                    Assert.False(hadFailed);
                    try
                    {
                        if (async)
                        {
                            await entryStream.WriteAsync(content, XunitCancellationToken);
                        }
                        else
                        {
                            entryStream.Write(content);
                        }
                    }
                    finally
                    {
                        await DisposeAsync(entryStream, async);
                    }
                }
                catch (IOException)
                {
                    Assert.True(stream.HasFailed);
                }
            }

            if (stream.WritesBeforeFailure < 0 && stream.HasFailed)
            {
                var exception = await Assert.ThrowsAsync<IOException>(() => DisposeAsync(archive, async));
                Assert.Equal("There is not enough space on the disk", exception.Message);
            }
            else
            {
                var exception = await Record.ExceptionAsync(() => DisposeAsync(archive, async));
                Assert.Equal(stream.HasFailed, exception is IOException);
            }

            if (!stream.HasFailed)
                break;

            // Disposing again does not complete it
            await DisposeAsync(archive, async);
            Assert.Throws<InvalidDataException>(() => new SevenZipArchive(new MemoryStream(stream.ToArray())));
            failures++;
        }

        Assert.True(failures > 5);
    }

    private static CancellationToken XunitCancellationToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Create_CanceledWrite_TheArchiveIsNotCompleted()
    {
        using var source = new CancellationTokenSource();
        using var stream = new SevenZipTestStream { WritingAsync = source.Cancel };
        using var archive = new SevenZipArchive(stream, SevenZipArchiveMode.Create, leaveOpen: true, readerOptions: null, new SevenZipCompressionOptions { Method = SevenZipCompressionMethod.Copy });
        var entryStream = archive.CreateEntry("a").Open();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await entryStream.WriteAsync(new byte[10], source.Token));
        await entryStream.DisposeAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await archive.DisposeAsync());
        Assert.Equal(0, stream.Length);
    }

    [Theory]
    [MemberData(nameof(RoundTripData))]
    public async Task Create_AsyncOnlyStream(SevenZipCompressionMethod method, bool solid, bool encrypted, SevenZipFilter filter)
    {
        var options = new SevenZipCompressionOptions { Method = method, Solid = solid, Filter = filter, Level = 1, Password = encrypted ? Password : null, EncryptHeaders = encrypted };
        var random = CreateRandomContent(600_000, seed: 2);
        using var stream = new SevenZipTestStream { IsAsyncOnly = true };
        await using (var archive = new SevenZipArchive(stream, SevenZipArchiveMode.Create, leaveOpen: true, readerOptions: null, options))
        {
            archive.CreateEntry("dir/");
            await using (var content = archive.CreateEntry("app.exe").Open())
            {
                await content.WriteAsync(ExecutableContent, XunitCancellationToken);
                await content.FlushAsync(XunitCancellationToken);
            }

            await using (var content = archive.CreateEntry("random.bin").Open())
            {
                await content.WriteAsync(random, XunitCancellationToken);
            }

            await archive.CreateEntryFromFileAsync(GetPath("lzma2.7z"), "file.7z", XunitCancellationToken);
        }

        using var result = new SevenZipArchive(new MemoryStream(stream.ToArray()), SevenZipArchiveMode.Read, leaveOpen: false, new ArchiveReaderOptions { Password = Password }, compressionOptions: null);
        Assert.Equal(["dir/", "app.exe", "random.bin", "file.7z"], result.Entries.Select(entry => entry.FullName).ToArray());
        Assert.Equal(ExecutableContent, ReadAll(result.Entries[1]));
        Assert.Equal(random, ReadAll(result.Entries[2]));
        Assert.Equal(File.ReadAllBytes(GetPath("lzma2.7z")), ReadAll(result.Entries[3]));
    }

    [Fact]
    public void Create_CreateEntryFromFile_MissingFile()
    {
        using var stream = new MemoryStream();
        using (var archive = new SevenZipArchive(stream, SevenZipArchiveMode.Create, leaveOpen: true))
        {
            Assert.Throws<FileNotFoundException>(() => archive.CreateEntryFromFile(GetPath("missing.7z"), "missing"));
            Assert.Throws<ArgumentException>(() => archive.CreateEntryFromFile(GetPath("copy.7z"), "directory/"));
            Assert.Empty(archive.Entries);

            // The archive can still be written
            archive.CreateEntryFromFile(GetPath("copy.7z"), "copy.7z");
            using (archive.CreateEntry("open").Open())
            {
                Assert.Throws<InvalidOperationException>(() => archive.CreateEntryFromFile(GetPath("copy.7z"), "other"));
            }

            Assert.HasCount(2, archive.Entries);
        }

        stream.Position = 0;
        using var result = new SevenZipArchive(stream);
        Assert.Equal(["copy.7z", "open"], result.Entries.Select(entry => entry.FullName).ToArray());
    }

    [Fact]
    public async Task CreateEntryFromFileAsync_Canceled()
    {
        // The source is read in several parts, and the operation is canceled after the first one
        var path = Path.Combine(Path.GetTempPath(), "mfc-7z-" + Guid.NewGuid().ToString("N"));
        var content = CreateRandomContent(1_000_000, seed: 3);
        await File.WriteAllBytesAsync(path, content, XunitCancellationToken);
        try
        {
            using var source = new CancellationTokenSource();
            using var stream = new SevenZipTestStream { WritingAsync = source.Cancel };
            var options = new SevenZipCompressionOptions { Method = SevenZipCompressionMethod.Copy };
            using var archive = new SevenZipArchive(stream, SevenZipArchiveMode.Create, leaveOpen: true, readerOptions: null, options);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => archive.CreateEntryFromFileAsync(path, "a", source.Token));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await archive.DisposeAsync());

            // In Update mode, the new entries are in a temporary file: the entry is removed, and the others are kept
            var original = CreateArchive(options, ("hello.txt", HelloContent));
            using var updated = new MemoryStream();
            updated.Write(original);
            using var updatedArchive = new SevenZipArchive(updated, SevenZipArchiveMode.Update, leaveOpen: true, readerOptions: null, options);
            updatedArchive.CreateEntryFromFile(path, "b");
            await using (var entryStream = updatedArchive.CreateEntry("c").Open())
            {
                await entryStream.WriteAsync(DataContent, XunitCancellationToken);
            }

            using var alreadyCanceled = new CancellationTokenSource();
            await alreadyCanceled.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => updatedArchive.CreateEntryFromFileAsync(path, "d", alreadyCanceled.Token));
            await updatedArchive.DisposeAsync();
            using var result = new SevenZipArchive(updated);
            Assert.Equal(["hello.txt", "b", "c"], result.Entries.Select(entry => entry.FullName).ToArray());
            Assert.Equal(content, ReadAll(result.Entries[1]));
            Assert.Equal(DataContent, ReadAll(result.Entries[2]));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Create_Abort()
    {
        using var stream = new MemoryStream();
        using (var archive = new SevenZipArchive(stream, SevenZipArchiveMode.Create, leaveOpen: true))
        {
            using (var content = archive.CreateEntry("a.txt").Open())
            {
                content.Write(DataContent);
            }

            var open = archive.CreateEntry("b.txt").Open();
            open.Write(DataContent);
            archive.Abort();
            archive.Abort();
            Assert.Throws<InvalidOperationException>(() => open.Write(DataContent));
            open.Dispose();
            Assert.Throws<InvalidOperationException>(() => archive.CreateEntry("c.txt"));
        }

        Assert.Throws<InvalidDataException>(() => new SevenZipArchive(new MemoryStream(stream.ToArray())));

        using var readOnly = OpenFixture("copy.7z");
        Assert.Throws<NotSupportedException>(readOnly.Abort);
    }

    [Fact]
    public void Create_TruncatesTheStream()
    {
        var expected = CreateArchive(new SevenZipCompressionOptions { FixedLastWriteTime = FixtureTime }, ("a.txt", HelloContent));
        using var stream = new MemoryStream();
        stream.Write(CreateRandomContent(5000, seed: 4));
        stream.Position = 10;
        using (var archive = new SevenZipArchive(stream, SevenZipArchiveMode.Create, leaveOpen: true, readerOptions: null, new SevenZipCompressionOptions { FixedLastWriteTime = FixtureTime }))
        {
            using var content = archive.CreateEntry("a.txt").Open();
            content.Write(HelloContent);
        }

        Assert.Equal(expected, stream.ToArray()[10..]);
        Assert.Equal(CreateRandomContent(5000, seed: 4)[..10], stream.ToArray()[..10]);
    }

    [Fact]
    public void Create_Times()
    {
        var path = GetPath("copy.7z");
        SevenZipArchive Create(SevenZipCompressionOptions options)
        {
            var stream = new MemoryStream();
            using (var archive = new SevenZipArchive(stream, SevenZipArchiveMode.Create, leaveOpen: true, readerOptions: null, options))
            {
                archive.CreateEntryFromFile(path, "file");
                archive.CreateEntry("empty");
            }

            return new SevenZipArchive(stream);
        }

        using (var archive = Create(new SevenZipCompressionOptions()))
        {
            // As 7-Zip, only the last write time
            Assert.Equal(new DateTimeOffset(File.GetLastWriteTimeUtc(path)), archive.Entries[0].LastWriteTime);
            Assert.Null(archive.Entries[0].CreationTime);
            Assert.Null(archive.Entries[0].LastAccessTime);
            Assert.NotNull(archive.Entries[1].LastWriteTime);
        }

        using (var archive = Create(new SevenZipCompressionOptions { StoreCreationTime = true, StoreLastAccessTime = true, StoreLastWriteTime = false }))
        {
            Assert.Null(archive.Entries[0].LastWriteTime);
            Assert.NotNull(archive.Entries[0].CreationTime);
            Assert.NotNull(archive.Entries[0].LastAccessTime);
            Assert.Null(archive.Entries[1].LastWriteTime);
        }

        using (var archive = Create(new SevenZipCompressionOptions { FixedLastWriteTime = FixtureTime }))
        {
            Assert.Equal(FixtureTime, archive.Entries[0].LastWriteTime);
            Assert.Equal(FixtureTime, archive.Entries[1].LastWriteTime);
        }
    }

    [Fact]
    public void Create_NameWithLoneSurrogate()
    {
        // The names of NTFS are not always valid UTF-16
        var name = "a\uD800b\\c";
        var data = CreateArchive(new SevenZipCompressionOptions { CompressHeaders = false }, (name, HelloContent));
        byte[] expected = [(byte)'a', 0, 0x00, 0xD8, (byte)'b', 0, (byte)'\\', 0, (byte)'c', 0, 0, 0];
        Assert.True(data.AsSpan().IndexOf(expected) > 0);
    }

    public static TheoryData<SevenZipFilter[], int> FilterChains() => new()
    {
        { [SevenZipFilter.Delta], 1 },
        { [SevenZipFilter.Delta], 256 },
        { [SevenZipFilter.X86, SevenZipFilter.Delta], 4 },
        { [SevenZipFilter.Delta, SevenZipFilter.Arm64, SevenZipFilter.RiscV], 3 },
        { [SevenZipFilter.Bcj2], 1 },
        { [SevenZipFilter.Delta, SevenZipFilter.Arm64, SevenZipFilter.Bcj2], 2 },
        { [], 1 },
    };

    [Theory]
    [MemberData(nameof(FilterChains))]
    public void RoundTrip_FilterChains(SevenZipFilter[] filters, int distance)
    {
        foreach (var password in new[] { null, Password })
        {
            RoundTripCore(new SevenZipCompressionOptions { Level = 1, Filters = filters, DeltaDistance = distance, Password = password }, password);
        }
    }

    [Fact]
    public void Create_DeltaFilterReducesSamples()
    {
        // 16-bit samples of a slow wave
        var samples = new byte[200_000];
        for (var i = 0; i < samples.Length / 2; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(samples.AsSpan(i * 2), (short)(20_000 * Math.Sin(i / 500d)));
        }

        var plain = CreateArchive(new SevenZipCompressionOptions(), ("a.raw", samples));
        var delta = CreateArchive(new SevenZipCompressionOptions { Filter = SevenZipFilter.Delta, DeltaDistance = 2 }, ("a.raw", samples));
        Assert.HasCountLessThan(plain.Length / 2, delta);
    }

    [Fact]
    public void Create_InvalidOptions()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SevenZipCompressionOptions { DeltaDistance = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new SevenZipCompressionOptions { DeltaDistance = 257 });
        foreach (var options in new[]
        {
            new SevenZipCompressionOptions { EncryptHeaders = true },
            new SevenZipCompressionOptions { Method = SevenZipCompressionMethod.Ppmd, DictionarySize = int.MaxValue },
            new SevenZipCompressionOptions { Method = SevenZipCompressionMethod.Lzma, DictionarySize = int.MaxValue },
            new SevenZipCompressionOptions { Method = SevenZipCompressionMethod.Lzma2, DictionarySize = int.MaxValue },
#if NET11_0_OR_GREATER
            new SevenZipCompressionOptions { Method = SevenZipCompressionMethod.Zstandard, DictionarySize = (1 << 30) + 1 },
#endif
            new SevenZipCompressionOptions { Method = (SevenZipCompressionMethod)100 },
            new SevenZipCompressionOptions { Filter = (SevenZipFilter)100 },
            new SevenZipCompressionOptions { Filters = [SevenZipFilter.Auto] },
            new SevenZipCompressionOptions { Filters = [SevenZipFilter.Bcj2, SevenZipFilter.Delta] },
            new SevenZipCompressionOptions { Filters = [SevenZipFilter.Bcj2, SevenZipFilter.Bcj2] },
            new SevenZipCompressionOptions { Filters = [SevenZipFilter.Delta, SevenZipFilter.X86, SevenZipFilter.Delta, SevenZipFilter.X86] },
        })
        {
            using var stream = new MemoryStream([1, 2, 3]);
            Assert.Throws<ArgumentException>(() => new SevenZipArchive(stream, SevenZipArchiveMode.Create, leaveOpen: true, readerOptions: null, options));
            Assert.Equal<byte>([1, 2, 3], stream.ToArray());
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    public void Create_BZip2_SeveralThreads_SameArchive(int level)
    {
        // Several blocks at both levels
        var content = new byte[2_000_000];
        for (var i = 0; i < content.Length; i++)
        {
            content[i] = (byte)((i * 31) ^ (i >> 7));
        }

        var expected = Write(maxDegreeOfParallelism: 1);
        Assert.Equal<byte>(expected, Write(maxDegreeOfParallelism: 4));

        using var result = new SevenZipArchive(new MemoryStream(expected));
        using var copy = new MemoryStream();
        using (var stream = Assert.Single(result.Entries).Open())
        {
            stream.CopyTo(copy);
        }

        Assert.Equal<byte>(content, copy.ToArray());

        byte[] Write(int maxDegreeOfParallelism)
        {
            var output = new MemoryStream();
            var options = new SevenZipCompressionOptions { Method = SevenZipCompressionMethod.BZip2, Level = level, MaxDegreeOfParallelism = maxDegreeOfParallelism, StoreLastWriteTime = false };
            using (var archive = new SevenZipArchive(output, SevenZipArchiveMode.Create, leaveOpen: true, readerOptions: null, options))
            {
                using var stream = archive.CreateEntry("file.bin").Open();
                stream.Write(content);
            }

            return output.ToArray();
        }
    }

    [Fact]
    public void Create_PpmdModelsFitTheContent()
    {
        // As 7-Zip: 16 times the content, at least 64 KiB, and at most the size of the level
        Assert.Equal(1u << 16, Ppmd7EncoderStream.ReduceMemorySize(1u << 24, 505));
        Assert.Equal(1u << 16, Ppmd7EncoderStream.ReduceMemorySize(1u << 24, 4096));
        Assert.Equal(1u << 17, Ppmd7EncoderStream.ReduceMemorySize(1u << 24, 4097));
        Assert.Equal(1u << 24, Ppmd7EncoderStream.ReduceMemorySize(1u << 24, 1 << 24));
        Assert.Equal(5000u, Ppmd7EncoderStream.ReduceMemorySize(5000, 1));

        var path = GetPath("nonsolid.7z");
        var before = GC.GetAllocatedBytesForCurrentThread();
        using var stream = new MemoryStream();
        using (var archive = new SevenZipArchive(stream, SevenZipArchiveMode.Create, leaveOpen: true, readerOptions: null, new SevenZipCompressionOptions { Method = SevenZipCompressionMethod.Ppmd, Level = 9, Solid = false }))
        {
            for (var i = 0; i < 30; i++)
            {
                archive.CreateEntryFromFile(path, i.ToString(CultureInfo.InvariantCulture));
            }
        }

        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 8 * 1024 * 1024);
        var expected = File.ReadAllBytes(path);
        using var result = new SevenZipArchive(stream);
        Assert.All(result.Entries, entry => Assert.Equal(expected, ReadAll(entry)));
        Assert.Equal(result.Entries[0].CompressedLength, result.Entries[29].CompressedLength);
    }

    [Fact]
    public void Create_PpmdModelIsReused()
    {
        // Without the lengths, the models have the size of the level (16 MiB)
        var before = GC.GetAllocatedBytesForCurrentThread();
        var data = CreateArchive(new SevenZipCompressionOptions { Method = SevenZipCompressionMethod.Ppmd, Solid = false }, [.. Enumerable.Range(0, 20).Select(i => ($"{i}", (byte[]?)DataContent))]);
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 32 * 1024 * 1024);
        using var archive = new SevenZipArchive(new MemoryStream(data));
        Assert.All(archive.Entries, entry => Assert.Equal(archive.Entries[0].CompressedLength, entry.CompressedLength));
        Assert.Equal(DataContent, ReadAll(archive.Entries[0]));
        Assert.Equal(DataContent, ReadAll(archive.Entries[19]));
    }

    [Fact]
    public void Read_ModesAreChecked()
    {
        using var archive = OpenFixture("copy.7z");
        Assert.Throws<NotSupportedException>(() => archive.CreateEntry("a.txt"));
        Assert.Throws<NotSupportedException>(archive.Entries[0].Delete);
        Assert.Throws<NotSupportedException>(() => archive.Entries[0].SetLastWriteTime(null));
        Assert.Throws<InvalidOperationException>(() => archive.GetEntry("emptydir/")!.Open());
    }

    [Fact]
    public void Update_AddDeleteReplace()
    {
        var options = new SevenZipCompressionOptions { Method = SevenZipCompressionMethod.Deflate, Solid = false, Password = Password };
        var original = CreateArchive(options, ("a.txt", HelloContent), ("b.txt", DataContent), ("c.txt", UnicodeContent), ("dir/", null));
        var readerOptions = new ArchiveReaderOptions { Password = Password };
        int aPackSize;
        int bPackSize;
        int cPackSize;
        using (var archive = new SevenZipArchive(new MemoryStream(original), SevenZipArchiveMode.Read, leaveOpen: false, readerOptions, compressionOptions: null))
        {
            aPackSize = (int)archive.GetEntry("a.txt")!.CompressedLength;
            bPackSize = (int)archive.GetEntry("b.txt")!.CompressedLength;
            cPackSize = (int)archive.GetEntry("c.txt")!.CompressedLength;
        }

        using var stream = new MemoryStream();
        stream.Write(original);
        using (var archive = new SevenZipArchive(stream, SevenZipArchiveMode.Update, leaveOpen: true, readerOptions, options))
        {
            Assert.Equal(HelloContent, ReadAll(archive.GetEntry("a.txt")!));
            archive.GetEntry("b.txt")!.Delete();
            Assert.Null(archive.GetEntry("b.txt"));

            // Replace: delete, then create
            archive.GetEntry("c.txt")!.SetLastWriteTime(FixtureTime);
            using (var content = archive.CreateEntry("d.txt").Open())
            {
                content.Write(DataContent);
            }
        }

        var updated = stream.ToArray();

        // The folders of a.txt and c.txt are copied without being decoded: their encrypted bytes (with their IVs) are kept
        Assert.Equal(original.AsSpan(32, aPackSize).ToArray(), updated.AsSpan(32, aPackSize).ToArray());
        Assert.Equal(original.AsSpan(32 + aPackSize + bPackSize, cPackSize).ToArray(), updated.AsSpan(32 + aPackSize, cPackSize).ToArray());

        using (var archive = new SevenZipArchive(new MemoryStream(updated), SevenZipArchiveMode.Read, leaveOpen: false, readerOptions, compressionOptions: null))
        {
            Assert.Equal(["a.txt", "c.txt", "dir/", "d.txt"], archive.Entries.Select(entry => entry.FullName).ToArray());
            Assert.Equal(HelloContent, ReadAll(archive.GetEntry("a.txt")!));
            Assert.Equal(UnicodeContent, ReadAll(archive.GetEntry("c.txt")!));
            Assert.Equal(FixtureTime, archive.GetEntry("c.txt")!.LastWriteTime);
            Assert.Equal(DataContent, ReadAll(archive.GetEntry("d.txt")!));
        }

        // Replace an entry of the updated archive
        stream.Position = 0;
        using (var archive = new SevenZipArchive(stream, SevenZipArchiveMode.Update, leaveOpen: true, readerOptions, options))
        {
            archive.GetEntry("a.txt")!.Delete();
            using var content = archive.CreateEntry("a.txt").Open();
            content.Write(DataContent);
        }

        stream.Position = 0;
        using (var archive = new SevenZipArchive(stream, SevenZipArchiveMode.Read, leaveOpen: true, readerOptions, compressionOptions: null))
        {
            Assert.Equal(DataContent, ReadAll(archive.GetEntry("a.txt")!));
            Assert.HasCount(4, archive.Entries);
        }
    }

    [Fact]
    public void GetEntry_AfterEntriesAreAddedAndDeleted()
    {
        using var stream = new MemoryStream();
        using (var archive = new SevenZipArchive(stream, SevenZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var name in new[] { "a.txt", "b.txt", "a.txt", "dir/" })
            {
                archive.CreateEntry(name);
            }

            Assert.Same(archive.Entries[0], archive.GetEntry("a.txt"));
            var added = archive.CreateEntry("c.txt");
            Assert.Same(added, archive.GetEntry("c.txt"));
        }

        using (var archive = new SevenZipArchive(stream, SevenZipArchiveMode.Update, leaveOpen: true))
        {
            var entries = archive.Entries;
            var (first, second, third, directory) = (entries[0], entries[1], entries[2], entries[3]);
            Assert.Same(first, archive.GetEntry("a.txt"));
            Assert.Same(directory, archive.GetEntry("dir/"));
            Assert.Null(archive.GetEntry("dir"));
            Assert.Null(archive.GetEntry("A.txt"));

            first.Delete();
            Assert.Same(third, archive.GetEntry("a.txt"));
            Assert.Equal(["b.txt", "a.txt", "dir/", "c.txt"], entries.Select(entry => entry.FullName));
            var added = archive.CreateEntry("a.txt");
            Assert.Same(third, archive.GetEntry("a.txt"));
            third.Delete();
            Assert.Same(added, archive.GetEntry("a.txt"));
            added.Delete();
            Assert.Null(archive.GetEntry("a.txt"));
            Assert.HasCount(3, entries);
            second.Delete();
            Assert.Same(directory, entries[0]);
            Assert.Same(archive.CreateEntry("b.txt"), archive.GetEntry("b.txt"));
        }

        var closed = new SevenZipArchive(stream, SevenZipArchiveMode.Read, leaveOpen: true);
        Assert.Equal(["dir/", "c.txt", "b.txt"], closed.Entries.Select(entry => entry.FullName));
        closed.Dispose();
        Assert.Throws<ObjectDisposedException>(() => closed.GetEntry("c.txt"));
    }

    [Fact]
    public void Update_SolidFolderIsRecompressed()
    {
        var options = new SevenZipCompressionOptions { Method = SevenZipCompressionMethod.Deflate };
        var original = CreateArchive(options, ("a.txt", HelloContent), ("b.txt", DataContent), ("c.txt", UnicodeContent));
        using var stream = new MemoryStream();
        stream.Write(original);
        using (var archive = new SevenZipArchive(stream, SevenZipArchiveMode.Update, leaveOpen: true, readerOptions: null, options))
        {
            archive.GetEntry("b.txt")!.Delete();
            var e = archive.CreateEntry("e.txt");
            using (var content = e.Open())
            {
                content.Write(HelloContent);
            }

            // A new entry deleted before the archive is written
            e.Delete();
            using (var content = archive.CreateEntry("f.txt").Open())
            {
                content.Write(UnicodeContent);
            }
        }

        stream.Position = 0;
        using (var archive = new SevenZipArchive(stream))
        {
            Assert.Equal(["a.txt", "c.txt", "f.txt"], archive.Entries.Select(entry => entry.FullName).ToArray());
            Assert.Equal(HelloContent, ReadAll(archive.GetEntry("a.txt")!));
            Assert.Equal(UnicodeContent, ReadAll(archive.GetEntry("c.txt")!));
            Assert.Equal(UnicodeContent, ReadAll(archive.GetEntry("f.txt")!));
        }
    }

    [Fact]
    public void Update_WithoutChangesKeepsTheArchive()
    {
        var original = File.ReadAllBytes(GetPath("copy.7z"));
        using var stream = new MemoryStream();
        stream.Write(original);
        using (var archive = new SevenZipArchive(stream, SevenZipArchiveMode.Update, leaveOpen: true))
        {
            Assert.Equal(HelloContent, ReadAll(archive.GetEntry("hello.txt")!));
        }

        Assert.Equal(original, stream.ToArray());
    }

    [Fact]
    public void Update_FixtureFromSevenZip()
    {
        using var stream = new MemoryStream();
        stream.Write(File.ReadAllBytes(GetPath("deflate.7z")));
        using (var archive = new SevenZipArchive(stream, SevenZipArchiveMode.Update, leaveOpen: true, readerOptions: null, new SevenZipCompressionOptions { Method = SevenZipCompressionMethod.Copy }))
        {
            archive.GetEntry("empty.txt")!.Delete();
            archive.GetEntry("sub/data.txt")!.Delete();
        }

        stream.Position = 0;
        using (var archive = new SevenZipArchive(stream))
        {
            Assert.HasCount(4, archive.Entries);
            Assert.Equal(HelloContent, ReadAll(archive.GetEntry("hello.txt")!));
            Assert.Equal(UnicodeContent, ReadAll(archive.GetEntry(UnicodeName)!));
        }
    }

    private static MemoryStream CreateExpandableStream(byte[] content)
    {
        var stream = new MemoryStream();
        stream.Write(content);
        return stream;
    }

    private static SevenZipArchive OpenUpdate(Stream stream, string? readerPassword, SevenZipCompressionOptions? options = null)
    {
        return new SevenZipArchive(stream, SevenZipArchiveMode.Update, leaveOpen: true, new ArchiveReaderOptions { Password = readerPassword }, options);
    }

    private static SevenZipArchive OpenRead(MemoryStream stream, string? password)
    {
        return new SevenZipArchive(new MemoryStream(stream.ToArray()), SevenZipArchiveMode.Read, leaveOpen: false, new ArchiveReaderOptions { Password = password }, compressionOptions: null);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Update_KeepsTheEncryption(bool encryptHeaders)
    {
        var original = CreateArchive(new SevenZipCompressionOptions { Level = 1, Password = Password, EncryptHeaders = encryptHeaders }, ("a.txt", HelloContent), ("b.txt", DataContent), ("c.txt", UnicodeContent));
        using var stream = CreateExpandableStream(original);
        using (var archive = OpenUpdate(stream, Password))
        {
            archive.GetEntry("b.txt")!.Delete();
            using var content = archive.CreateEntry("d.txt").Open();
            content.Write(HelloContent);
        }

        if (encryptHeaders)
        {
            Assert.Throws<ArchivePasswordException>(() => OpenRead(stream, password: null));
        }

        using (var archive = OpenRead(stream, Password))
        {
            Assert.Equal(["a.txt", "c.txt", "d.txt"], archive.Entries.Select(entry => entry.FullName).ToArray());
            Assert.All(archive.Entries, entry => Assert.True(entry.IsEncrypted));
            Assert.Equal(UnicodeContent, ReadAll(archive.Entries[1]));
        }

        // A metadata edit keeps the encryption of the headers
        using (var archive = OpenUpdate(stream, Password, new SevenZipCompressionOptions { Level = 1 }))
        {
            archive.Entries[0].SetLastWriteTime(FixtureTime);
        }

        if (encryptHeaders)
        {
            Assert.Throws<ArchivePasswordException>(() => OpenRead(stream, password: null));
        }

        using (var archive = OpenRead(stream, Password))
        {
            Assert.Equal(FixtureTime, archive.Entries[0].LastWriteTime);
        }
    }

    [Theory]
    [InlineData("other", true)]
    [InlineData("other", false)]
    [InlineData("", true)]
    [InlineData("", false)]
    public void Update_ChangesThePassword(string newPassword, bool addsEntry)
    {
        var original = CreateArchive(new SevenZipCompressionOptions { Level = 1, Password = Password, EncryptHeaders = true, Solid = false }, ("a.txt", HelloContent), ("b.txt", DataContent));
        using var stream = CreateExpandableStream(original);
        using (var archive = OpenUpdate(stream, Password, new SevenZipCompressionOptions { Level = 1, Password = newPassword }))
        {
            if (addsEntry)
            {
                using var content = archive.CreateEntry("c.txt").Open();
                content.Write(UnicodeContent);
            }
        }

        if (newPassword.Length > 0)
        {
            Assert.Throws<ArchivePasswordException>(() => OpenRead(stream, Password));
        }

        using var result = OpenRead(stream, newPassword.Length > 0 ? newPassword : null);
        Assert.All(result.Entries, entry => Assert.Equal(newPassword.Length > 0, entry.IsEncrypted));
        Assert.Equal(HelloContent, ReadAll(result.Entries[0]));
        Assert.Equal(DataContent, ReadAll(result.Entries[1]));
        if (addsEntry)
        {
            Assert.Equal(UnicodeContent, ReadAll(result.Entries[2]));
        }
    }

    [Fact]
    public void Update_EncryptsTheHeaders()
    {
        using var stream = CreateExpandableStream(CreateArchive(new SevenZipCompressionOptions { Level = 1, Password = Password }, ("a.txt", HelloContent)));
        OpenUpdate(stream, Password, new SevenZipCompressionOptions { Password = Password, EncryptHeaders = true }).Dispose();

        Assert.Throws<ArchivePasswordException>(() => OpenRead(stream, password: null));
        using var result = OpenRead(stream, Password);
        Assert.Equal(HelloContent, ReadAll(result.Entries[0]));
    }

    [Fact]
    public void Update_ArchiveWithoutContent_UsesThePassword()
    {
        // The archive has no encrypted data, although it was created with the password
        using var stream = CreateExpandableStream(CreateArchive(new SevenZipCompressionOptions { Password = Password }, ("empty.txt", [])));
        using (var archive = OpenUpdate(stream, Password))
        {
            using var content = archive.CreateEntry("b.txt").Open();
            content.Write(DataContent);
        }

        using var result = OpenRead(stream, Password);
        Assert.True(result.Entries[1].IsEncrypted);
        Assert.Equal(DataContent, ReadAll(result.Entries[1]));
    }

    [Fact]
    public void Update_NotEncryptedArchiveStaysNotEncrypted()
    {
        using var stream = CreateExpandableStream(CreateArchive(new SevenZipCompressionOptions { Level = 1 }, ("a.txt", HelloContent)));
        using (var archive = OpenUpdate(stream, Password))
        {
            using var content = archive.CreateEntry("b.txt").Open();
            content.Write(DataContent);
        }

        using var result = OpenRead(stream, password: null);
        Assert.Equal(DataContent, ReadAll(result.Entries[1]));
    }

    private static SevenZipDatabase ReadDatabase(Stream stream, SevenZipDecoderContext context, bool allowStub)
    {
        return SevenZipArchiveFormat.ReadDatabaseAsync(stream, context, allowStub, async: false, CancellationToken.None).GetCompletedResult();
    }

    /// <summary>Creates an archive with uncompressed headers whose header is built from the folders of another one.</summary>
    private static byte[] CreateArchiveWithHeader(Func<SevenZipDatabase, byte[]> createHeader)
    {
        var data = CreateArchive(new SevenZipCompressionOptions { Method = SevenZipCompressionMethod.Copy, CompressHeaders = false }, ("a.txt", HelloContent), ("b.txt", DataContent));
        var database = ReadDatabase(new MemoryStream(data), new SevenZipDecoderContext(new ArchiveReaderOptions()), allowStub: false);
        var header = createHeader(database);
        var offset = BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(12));
        byte[] result = [.. data.AsSpan(0, (int)(32 + offset)), .. header];
        BinaryPrimitives.WriteInt64LittleEndian(result.AsSpan(20), header.Length);
        SetNextHeader(result, header);
        return result;
    }

    [Fact]
    public void Update_KeepsTheAntiItemsAndTheArchiveProperties()
    {
        byte[] properties = [0x20, 3, 1, 2, 3, 0];
        var original = CreateArchiveWithHeader(database =>
        {
            SevenZipFileItem[] files =
            [
                new() { Name = "deleted.txt", IsAnti = true },
                database.Files[0],
                new() { Name = "deleted-directory", IsAnti = true, IsDirectory = true },
                database.Files[1],
                new() { Name = "replaced.txt", IsAnti = true },
            ];
            return SevenZipHeaderWriter.WriteHeader(0, database.Folders, files, properties);
        });

        using var stream = CreateExpandableStream(original);
        using (var archive = OpenUpdate(stream, readerPassword: null, new SevenZipCompressionOptions { Method = SevenZipCompressionMethod.Copy }))
        {
            Assert.HasCount(2, archive.Entries);
            archive.GetEntry("a.txt")!.Delete();
            using var content = archive.CreateEntry("replaced.txt").Open();
            content.Write(UnicodeContent);
        }

        var updated = ReadDatabase(stream, new SevenZipDecoderContext(new ArchiveReaderOptions()), allowStub: false);
        Assert.Equal(properties, updated.ArchiveProperties);
        Assert.Equal([("deleted.txt", true, false), ("deleted-directory", true, true), ("b.txt", false, false), ("replaced.txt", false, false)], updated.Files.Select(file => (file.Name, file.IsAnti, file.IsDirectory)).ToArray());
        using var result = OpenRead(stream, password: null);
        Assert.Equal(DataContent, ReadAll(result.GetEntry("b.txt")!));
        Assert.Equal(UnicodeContent, ReadAll(result.GetEntry("replaced.txt")!));
    }

    [Fact]
    public void Update_RefusesToLoseComments()
    {
        var original = CreateArchiveWithHeader(database =>
        {
            // Add a comment (0x16) before the end of the files and of the header
            var header = SevenZipHeaderWriter.WriteHeader(0, database.Folders, database.Files, archiveProperties: []);
            return [.. header.AsSpan(0, header.Length - 2), 0x16, 3, 0, (byte)'c', 0, 0, 0];
        });

        using (var archive = new SevenZipArchive(new MemoryStream(original)))
        {
            Assert.Equal(HelloContent, ReadAll(archive.Entries[0]));
        }

        using var stream = CreateExpandableStream(original);
        Assert.Throws<NotSupportedException>(() => OpenUpdate(stream, readerPassword: null));
        Assert.Equal(original, stream.ToArray());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Update_AppendsToALargeArchive(bool async, bool encrypted)
    {
        var options = new SevenZipCompressionOptions { Method = SevenZipCompressionMethod.Copy, Password = encrypted ? Password : null, EncryptHeaders = encrypted };
        var large = CreateRandomContent(1_500_000, seed: 5);
        var original = CreateArchive(options, ("large.bin", large), ("a.txt", HelloContent));
        using var stream = new SevenZipTestStream();
        stream.Write(original);
        var expectedEntries = new List<(string Name, byte[] Content)> { ("large.bin", large), ("a.txt", HelloContent) };

        for (var i = 0; i < 3; i++)
        {
            var writtenLength = stream.WrittenLength;
            using var archive = OpenUpdate(stream, encrypted ? Password : null, new SevenZipCompressionOptions { Level = 1 });
            stream.IsAsyncOnly = async;
            await using (var content = archive.CreateEntry($"new{i}.txt").Open())
            {
                await content.WriteAsync(DataContent, XunitCancellationToken);
            }

            archive.Entries[0].SetLastWriteTime(FixtureTime.AddDays(i));
            await DisposeAsync(archive, async);
            stream.IsAsyncOnly = false;
            expectedEntries.Add(($"new{i}.txt", DataContent));

            Assert.True(stream.WrittenLength - writtenLength < 3000);

            // Every folder has files: some readers do not support the empty ones
            stream.Position = 0;
            var folders = ReadDatabase(stream, new SevenZipDecoderContext(new ArchiveReaderOptions { Password = encrypted ? Password : null }), allowStub: false).Folders;
            Assert.HasCount(i + 2, folders);
            Assert.All(folders, folder => Assert.True(folder.UnpackStreamCount > 0));
            using var result = OpenRead(stream, encrypted ? Password : null);
            Assert.Equal(expectedEntries.Select(entry => entry.Name).ToArray(), result.Entries.Select(entry => entry.FullName).ToArray());
            Assert.Equal(FixtureTime.AddDays(i), result.Entries[0].LastWriteTime);
            for (var j = 0; j < expectedEntries.Count; j++)
            {
                Assert.Equal(expectedEntries[j].Content, ReadAll(result.Entries[j]));
            }
        }

        // Only the metadata
        using (var archive = OpenUpdate(stream, encrypted ? Password : null))
        {
            archive.Entries[1].SetAttributes(FileAttributes.ReadOnly);
        }

        using (var result = OpenRead(stream, encrypted ? Password : null))
        {
            Assert.Equal(FileAttributes.ReadOnly, result.Entries[1].Attributes);
            Assert.HasCount(5, result.Entries);
        }

        // A deletion writes a compact archive, without the previous headers
        using (var archive = OpenUpdate(stream, encrypted ? Password : null, new SevenZipCompressionOptions { Method = SevenZipCompressionMethod.Copy }))
        {
            archive.GetEntry("new0.txt")!.Delete();
            archive.GetEntry("new1.txt")!.Delete();
            archive.GetEntry("new2.txt")!.Delete();
        }

        Assert.True(Math.Abs(stream.Length - original.Length) < 100);
        using (var result = OpenRead(stream, encrypted ? Password : null))
        {
            Assert.Equal(large, ReadAll(result.Entries[0]));
            Assert.Equal(HelloContent, ReadAll(result.Entries[1]));
        }
    }

    [Fact]
    public void Update_DoesNotKeepThePlainHeadersOfAnArchiveWhoseHeadersAreEncrypted()
    {
        using var stream = CreateExpandableStream(CreateArchive(new SevenZipCompressionOptions { Method = SevenZipCompressionMethod.Copy, CompressHeaders = false }, ("secret-name", CreateRandomContent(1_200_000, seed: 6))));
        var name = Encoding.Unicode.GetBytes("secret-name");
        Assert.True(stream.ToArray().AsSpan().IndexOf(name) > 0);
        using (var archive = OpenUpdate(stream, readerPassword: null, new SevenZipCompressionOptions { Password = Password, EncryptHeaders = true }))
        {
            archive.Entries[0].SetLastWriteTime(FixtureTime);
        }

        Assert.True(stream.ToArray().AsSpan().IndexOf(name) < 0);
        using var result = OpenRead(stream, Password);
        Assert.Equal("secret-name", result.Entries[0].FullName);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Update_FailedAppend_KeepsTheArchive(bool async, bool keepsFailing)
    {
        var large = CreateRandomContent(1_100_000, seed: 7);
        var original = CreateArchive(new SevenZipCompressionOptions { Method = SevenZipCompressionMethod.Copy }, ("large.bin", large));
        for (var failures = 0; ; failures++)
        {
            using var stream = new SevenZipTestStream { KeepsFailing = keepsFailing };
            stream.Write(original);
            using var archive = OpenUpdate(stream, readerPassword: null);
            using (var content = archive.CreateEntry("new.txt").Open())
            {
                content.Write(DataContent);
            }

            var time = archive.Entries[0].LastWriteTime;
            archive.Entries[0].SetLastWriteTime(FixtureTime);
            stream.WritesBeforeFailure = failures;
            var exception = await Record.ExceptionAsync(() => DisposeAsync(archive, async));
            if (!stream.HasFailed)
            {
                Assert.Null(exception);
                Assert.True(failures >= 5);
                break;
            }

            // Whatever the write that fails, the archive is the previous one
            Assert.IsType<IOException>(exception);
            using var result = OpenRead(stream, password: null);
            Assert.Equal("large.bin", Assert.Single(result.Entries).FullName);
            Assert.Equal(time, result.Entries[0].LastWriteTime);
            Assert.Equal(large, ReadAll(result.Entries[0]));
        }
    }

    [Fact]
    public async Task Update_AsyncOnlyStream()
    {
        var options = new SevenZipCompressionOptions { Method = SevenZipCompressionMethod.Copy, Solid = false };
        using var stream = new SevenZipTestStream();
        stream.Write(CreateArchive(options, ("a.txt", HelloContent), ("b.txt", DataContent)));
        using var archive = OpenUpdate(stream, readerPassword: null, options);
        stream.IsAsyncOnly = true;
        archive.Entries[0].Delete();
        await using (var content = archive.CreateEntry("c.txt").Open())
        {
            await content.WriteAsync(UnicodeContent, XunitCancellationToken);
        }

        await archive.DisposeAsync();
        using var result = OpenRead(stream, password: null);
        Assert.Equal(["b.txt", "c.txt"], result.Entries.Select(entry => entry.FullName).ToArray());
        Assert.Equal(DataContent, ReadAll(result.Entries[0]));
        Assert.Equal(UnicodeContent, ReadAll(result.Entries[1]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Update_FailedCopy_KeepsTheTemporaryFile(bool async)
    {
        var options = new SevenZipCompressionOptions { Method = SevenZipCompressionMethod.Copy };
        var original = CreateArchive(options, ("a.txt", HelloContent), ("b.txt", DataContent));
        using var stream = new SevenZipTestStream();
        stream.Write(original);
        using var archive = OpenUpdate(stream, readerPassword: null, options);
        archive.Entries[0].Delete();
        stream.WritesBeforeFailure = 0;
        var exception = await Assert.ThrowsAsync<IOException>(() => DisposeAsync(archive, async));
        Assert.IsType<IOException>(exception.InnerException);

        var start = exception.Message.IndexOf('\'', StringComparison.Ordinal) + 1;
        var path = exception.Message[start..exception.Message.LastIndexOf("'", StringComparison.Ordinal)];
        try
        {
            using var result = SevenZipFile.OpenRead(path);
            Assert.Equal("b.txt", Assert.Single(result.Entries).FullName);
            Assert.Equal(DataContent, ReadAll(result.Entries[0]));
            if (!OperatingSystem.IsWindows())
            {
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Update_FullDisk_KeepsTheArchive()
    {
        var original = CreateArchive(new SevenZipCompressionOptions(), ("a.txt", HelloContent));
        using var stream = new SevenZipTestStream();
        stream.Write(original);
        using var archive = OpenUpdate(stream, readerPassword: null);
        using (var content = archive.CreateEntry("b.txt").Open())
        {
            content.Write(CreateRandomContent(5000, seed: 8));
        }

        stream.FailsOnSetLength = true;
        Assert.Throws<IOException>(archive.Dispose);
        Assert.Equal(original, stream.ToArray());
    }

    [Fact]
    public void Update_Abort_KeepsTheArchive()
    {
        var original = CreateArchive(new SevenZipCompressionOptions(), ("a.txt", HelloContent), ("b.txt", DataContent));
        using var stream = CreateExpandableStream(original);
        using (var archive = OpenUpdate(stream, readerPassword: null))
        {
            archive.Entries[0].Delete();
            using (var content = archive.CreateEntry("c.txt").Open())
            {
                content.Write(DataContent);
            }

            archive.Abort();
            Assert.Throws<InvalidOperationException>(() => archive.CreateEntry("d.txt"));
        }

        Assert.Equal(original, stream.ToArray());
    }

    [Fact]
    public void Snippet_Read()
    {
        #region SevenZipArchive_Read
        var path = Path.Combine(AppContext.BaseDirectory, "TestData", "SevenZip", "lzma2.7z");
        using (var archive = new SevenZipArchive(File.OpenRead(path)))
        {
            var entry = archive.GetEntry("hello.txt");
            Assert.NotNull(entry);
            using var reader = new StreamReader(entry.Open());
            Assert.StartsWith("Hello, 7z!", reader.ReadToEnd(), StringComparison.Ordinal);
        }
        #endregion
    }

    [Fact]
    public async Task Snippet_CreateAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var stream = new SevenZipTestStream { IsAsyncOnly = true };

        #region SevenZipArchive_CreateAsync
        // The stream may refuse synchronous reads and writes
        await using (var archive = await SevenZipArchive.CreateAsync(stream, SevenZipArchiveMode.Create, leaveOpen: true, cancellationToken: cancellationToken))
        {
            await using var content = archive.CreateEntry("hello.txt").Open();
            await content.WriteAsync("Hello from 7z"u8.ToArray(), cancellationToken);
        }

        await using (var archive = await SevenZipArchive.CreateAsync(stream, leaveOpen: true, cancellationToken: cancellationToken))
        {
            using var reader = new StreamReader(await archive.GetEntry("hello.txt")!.OpenAsync(cancellationToken));
            Assert.Equal("Hello from 7z", await reader.ReadToEndAsync(cancellationToken));
        }
        #endregion

        await using (var archive = await SevenZipArchive.CreateAsync(stream, SevenZipArchiveMode.Update, leaveOpen: true, cancellationToken: cancellationToken))
        {
            await using var content = archive.CreateEntry("second.txt").Open();
            await content.WriteAsync(DataContent, cancellationToken);
        }

        await using var result = await SevenZipArchive.CreateAsync(stream, cancellationToken: cancellationToken);
        Assert.Equal(["hello.txt", "second.txt"], result.Entries.Select(entry => entry.FullName).ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CreateAsync_DisposesTheStreamWhenItFails(bool leaveOpen)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var invalidData = new MemoryStream(new byte[100]);
        await Assert.ThrowsAsync<InvalidDataException>(() => SevenZipArchive.CreateAsync(invalidData, leaveOpen: leaveOpen, cancellationToken: cancellationToken));
        Assert.Equal(leaveOpen, invalidData.CanRead);

        var invalidOptions = new MemoryStream();
        await Assert.ThrowsAnyAsync<ArgumentException>(() => SevenZipArchive.CreateAsync(invalidOptions, SevenZipArchiveMode.Create, leaveOpen, compressionOptions: new SevenZipCompressionOptions { Filters = [SevenZipFilter.Auto, SevenZipFilter.X86] }, cancellationToken: cancellationToken));
        Assert.Equal(leaveOpen, invalidOptions.CanRead);

        var canceled = new MemoryStream(CreateArchive(new SevenZipCompressionOptions(), ("a.txt", HelloContent)));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SevenZipArchive.CreateAsync(canceled, leaveOpen: leaveOpen, cancellationToken: new CancellationToken(canceled: true)));
    }

    [Fact]
    public void Snippet_Create()
    {
        #region SevenZipArchive_Create
        using var stream = new MemoryStream();
        using (var archive = new SevenZipArchive(stream, SevenZipArchiveMode.Create, leaveOpen: true))
        {
            // Each entry is compressed as it is written, into the current solid folder
            var entry = archive.CreateEntry("docs/readme.txt");
            using var writer = new StreamWriter(entry.Open());
            writer.Write("Hello from 7z");
        }

        stream.Position = 0;
        using (var archive = new SevenZipArchive(stream))
        {
            Assert.Equal("docs/readme.txt", archive.Entries[0].FullName);
        }
        #endregion
    }

    [Fact]
    public void Snippet_Parallel()
    {
        #region SevenZipArchive_Parallel
        var data = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("Hello, 7z!\n", 100_000)));
        var options = new SevenZipCompressionOptions
        {
            MaxDegreeOfParallelism = -1, // One thread per processor
            ParallelBlockSize = 16 * 1024 * 1024, // Smaller blocks than the default ones, to use more threads
        };

        using var stream = new MemoryStream();
        using (var archive = new SevenZipArchive(stream, SevenZipArchiveMode.Create, leaveOpen: true, readerOptions: null, options))
        {
            using var entryStream = archive.CreateEntry("data.txt").Open();
            entryStream.Write(data);
        }
        #endregion

        stream.Position = 0;
        using var result = new SevenZipArchive(stream);
        Assert.Equal(data, ReadAll(result.Entries[0]));
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(5, true)]
    [InlineData(5, false)]
    public void Create_Parallel(int level, bool solid)
    {
        var files = Enumerable.Range(0, 5).Select(i => LzmaCodecTests.CreateText(i * 100_000, seed: i)).ToArray();
        byte[] Create(int maxDegreeOfParallelism, string? password)
        {
            var options = new SevenZipCompressionOptions
            {
                Level = level,
                Solid = solid,
                Filter = SevenZipFilter.Arm64,
                Password = password,
                MaxDegreeOfParallelism = maxDegreeOfParallelism,
                ParallelBlockSize = 70_000,
            };
            using var stream = new MemoryStream();
            using (var archive = new SevenZipArchive(stream, SevenZipArchiveMode.Create, leaveOpen: true, readerOptions: null, options))
            {
                for (var i = 0; i < files.Length; i++)
                {
                    var entry = archive.CreateEntry($"{i}.txt");
                    entry.SetLastWriteTime(FixtureTime);
                    using var entryStream = entry.Open();
                    entryStream.Write(files[i]);
                }
            }

            return stream.ToArray();
        }

        Assert.Equal(Create(2, password: null), Create(-1, password: null));
        using var result = new SevenZipArchive(new MemoryStream(Create(4, Password)), SevenZipArchiveMode.Read, leaveOpen: false, new ArchiveReaderOptions { Password = Password }, compressionOptions: null);
        for (var i = 0; i < files.Length; i++)
        {
            Assert.Equal(files[i], ReadAll(result.Entries[i]));
        }
    }

    [Fact]
    public void ParallelOptions_Validation()
    {
        var options = new SevenZipCompressionOptions();
        Assert.Equal(1, options.MaxDegreeOfParallelism);
        Assert.Null(options.ParallelBlockSize);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.MaxDegreeOfParallelism = 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.MaxDegreeOfParallelism = -2);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.ParallelBlockSize = 4095);
    }

    [Fact]
    public void Snippet_Password()
    {
        #region SevenZipArchive_Password
        using var stream = new MemoryStream();
        var compressionOptions = new SevenZipCompressionOptions
        {
            Password = "secret",
            EncryptHeaders = true, // Also encrypt the names of the entries
        };

        using (var archive = new SevenZipArchive(stream, SevenZipArchiveMode.Create, leaveOpen: true, readerOptions: null, compressionOptions))
        {
            using var writer = new StreamWriter(archive.CreateEntry("secret.txt").Open());
            writer.Write("Top secret");
        }

        stream.Position = 0;
        var readerOptions = new ArchiveReaderOptions { Password = "secret" };
        using (var archive = new SevenZipArchive(stream, SevenZipArchiveMode.Read, leaveOpen: true, readerOptions, compressionOptions: null))
        {
            using var reader = new StreamReader(archive.Entries[0].Open());
            Assert.Equal("Top secret", reader.ReadToEnd());
        }
        #endregion
    }
}
