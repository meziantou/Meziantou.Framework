using System.Buffers.Binary;
using System.Text;
using Meziantou.Framework.Compression.Internals;
using Meziantou.Framework.Compression.Internals.SevenZip;

namespace Meziantou.Framework.Compression.Tests;

// The archives of TestData/SevenZip are made by 7-Zip 26.06 (7zz); TestData/SevenZip/README.md gives the command of each.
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

    private static void AssertStandardContent(SevenZipArchive archive)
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
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead, hello.UnixFileMode);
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
        // 3 AES coders, whose keys are derived with different salts and 2^10 iterations
        static byte[] CreateAesCoder(byte salt) => [0x24, 0x06, 0xF1, 0x07, 0x01, 0x03, 0x80 | 10, 0x00, salt];
        byte[] folder = [3, .. CreateAesCoder(1), .. CreateAesCoder(2), .. CreateAesCoder(3), 0, 1, 1, 2];
        var content = new byte[16];
        var data = CreateRawArchive(content, [0x01, .. CreateStreams(16, folder, [16, 16, 16]), .. CreateFilesInfo(["a.bin"]), 0x00]);
        using (var archive = OpenRaw(data, new ArchiveReaderOptions { Password = Password, MaxKeyDerivationIterations = 3 * 1024 }))
        {
            Assert.HasCount(16, ReadAll(archive.Entries[0]));
            Assert.HasCount(16, ReadAll(archive.Entries[0]));
        }

        using (var archive = OpenRaw(data, new ArchiveReaderOptions { Password = Password, MaxKeyDerivationIterations = (3 * 1024) - 1 }))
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
        Assert.Throws<InvalidDataException>(() => new SevenZipArchive(stream, SevenZipArchiveMode.Update, leaveOpen: true));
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
    public void LargeEntry_ContentIsNotBuffered(SevenZipCompressionMethod method)
    {
        var chunk = ZipTestData.CreateLargeEntryChunk();
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.7z");
        try
        {
            var options = new SevenZipCompressionOptions { Method = method, Level = 1 };
            var before = GC.GetAllocatedBytesForCurrentThread();
            using (var archive = new SevenZipArchive(File.Create(path), SevenZipArchiveMode.Create, leaveOpen: false, readerOptions: null, options))
            {
                using var stream = archive.CreateEntry("large.bin").Open();
                ZipTestData.WriteLargeEntry(stream, chunk);
            }

            Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, ZipTestData.LargeEntryMaxAllocatedBytes);

            // The compressed entry does not fit in the allowance either
            Assert.True(new FileInfo(path).Length > ZipTestData.LargeEntryMaxAllocatedBytes);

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

    [Fact]
    public void ExtractInParallel_CreatesTheLinksAfterTheFiles()
    {
        // Creating a link needs a privilege on Windows
        global::Xunit.Assert.SkipWhen(OperatingSystem.IsWindows(), "The test process may not have the privilege");
        using var stream = new MemoryStream();
        using (var archive = new SevenZipArchive(stream, SevenZipArchiveMode.Create, leaveOpen: true, readerOptions: null, new SevenZipCompressionOptions { Solid = false }))
        {
            // The target of a link goes up from a directory that a later file creates
            archive.CreateEntry("link").SetLinkTarget("dir/../a.txt");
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
