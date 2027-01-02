using System.Globalization;
using System.IO.Compression;
using System.Text;
using Meziantou.Framework.Compression.Internals.Zip;
using Meziantou.Xunit;

namespace Meziantou.Framework.Compression.Tests;

public sealed class ZipArchiveWriteTests
{
    private const string Password = "pässword";

    public static TheoryData<ZipCompressionMethod, ZipEncryption, bool> RoundTripCases()
    {
        var data = new TheoryData<ZipCompressionMethod, ZipEncryption, bool>();
        foreach (var method in WritableMethods)
        {
            foreach (var encryption in new[] { ZipEncryption.None, ZipEncryption.ZipCrypto, ZipEncryption.Aes128, ZipEncryption.Aes192, ZipEncryption.Aes256 })
            {
                data.Add(method, encryption, true);
                data.Add(method, encryption, false);
            }
        }

        return data;
    }

    internal static ZipCompressionMethod[] WritableMethods =>
    [
        ZipCompressionMethod.Stored,
        ZipCompressionMethod.Deflate,
        ZipCompressionMethod.BZip2,
        ZipCompressionMethod.Lzma,
        ZipCompressionMethod.Ppmd,
        ZipCompressionMethod.Xz,
#if NET11_0_OR_GREATER
        ZipCompressionMethod.Zstandard,
#endif
    ];

    [Theory]
    [MemberData(nameof(RoundTripCases))]
    public void RoundTrip(ZipCompressionMethod method, ZipEncryption encryption, bool seekable)
    {
        var password = encryption is ZipEncryption.None ? null : Password;
        var options = new ZipCompressionOptions { CompressionMethod = method, Password = password, Encryption = encryption };
        var files = CreateFiles();
        var data = Write(files, options, seekable);

        var readerOptions = new ArchiveReaderOptions { Password = password };
        using (var archive = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read, leaveOpen: false, readerOptions, compressionOptions: null))
        {
            Assert.Equal(files.Count + 1, archive.Entries.Count);
            var directory = archive.GetEntry("dir/")!;
            Assert.True(directory.IsDirectory);
            Assert.False(directory.IsEncrypted);
            foreach (var (name, content) in files)
            {
                var entry = archive.GetEntry(name)!;
                Assert.Equal(content.Length is 0 ? ZipCompressionMethod.Stored : method, entry.CompressionMethod);
                Assert.Equal(encryption, entry.EncryptionMethod);
                Assert.Equal(content.LongLength, entry.Length);
                Assert.Equal(content, ZipTestData.ReadAll(entry.Open()));
                Assert.Equal(!seekable || encryption is ZipEncryption.ZipCrypto, (entry.GeneralPurposeFlags & 8) != 0);
                if (encryption is ZipEncryption.Aes128 or ZipEncryption.Aes192 or ZipEncryption.Aes256)
                {
                    // AE-2 (no CRC) for the small entries, or for all of them when the stream is not seekable
                    Assert.Equal(!seekable || content.Length < 20, entry.Crc32 is null);
                }
                else
                {
                    Assert.Equal(System.IO.Hashing.Crc32.HashToUInt32(content), entry.Crc32);
                }
            }
        }

        AssertForwardReader(data, files, readerOptions);
        if (method is ZipCompressionMethod.Stored or ZipCompressionMethod.Deflate)
        {
            AssertBclReader(data, files, password);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RoundTrip_Async(bool seekable)
    {
        var files = CreateFiles();
        using var output = new MemoryStream();
        Stream stream = seekable ? output : ZipTestData.CreateNonSeekableWriteStream(output);
        var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true, readerOptions: null, new ZipCompressionOptions { Password = Password });
        await using (archive)
        {
            foreach (var (name, content) in files)
            {
                var entryStream = archive.CreateEntry(name).Open();
                await using (entryStream)
                {
                    await entryStream.WriteAsync(content, TestContext.Current.CancellationToken);
                }
            }
        }

        AssertForwardReader(output.ToArray(), files, new ArchiveReaderOptions { Password = Password });
    }

    public static TheoryData<ZipEncryption, bool, bool, int> DeflateSmallestSizeCases()
    {
        var data = new TheoryData<ZipEncryption, bool, bool, int>();
        foreach (var encryption in new[] { ZipEncryption.None, ZipEncryption.ZipCrypto, ZipEncryption.Aes256 })
        {
            foreach (var writeSize in new[] { 977, 65_536, int.MaxValue })
            {
                data.Add(encryption, true, false, writeSize);
                data.Add(encryption, false, false, writeSize);
                data.Add(encryption, true, true, writeSize);
                data.Add(encryption, false, true, writeSize);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(DeflateSmallestSizeCases))]
    public async Task Deflate_SmallestSize_RoundTrip(ZipEncryption encryption, bool seekable, bool async, int writeSize)
    {
        var files = CreateFiles();
        files["one.bin"] = [42];
        files["zeros.bin"] = new byte[700_000];
        files["large-random.bin"] = Ppmd7Tests.CreateRandomData(300_000, seed: 3);
        var password = encryption is ZipEncryption.None ? null : Password;
        var options = new ZipCompressionOptions { CompressionLevel = CompressionLevel.SmallestSize, Password = password, Encryption = encryption };
        using var output = new MemoryStream();
        var archive = new ZipArchive(seekable ? output : ZipTestData.CreateNonSeekableWriteStream(output), ZipArchiveMode.Create, leaveOpen: true, readerOptions: null, options);
        await using (async ? archive : null)
        using (async ? null : archive)
        {
            foreach (var (name, content) in files)
            {
                var stream = archive.CreateEntry(name).Open();
                await using (async ? stream : null)
                using (async ? null : stream)
                {
                    for (var offset = 0; offset < content.Length;)
                    {
                        var length = Math.Min(writeSize, content.Length - offset);
                        if (async)
                        {
                            await stream.WriteAsync(content.AsMemory(offset, length), TestContext.Current.CancellationToken);
                        }
                        else
                        {
                            stream.Write(content, offset, length);
                        }

                        offset += length;
                    }

                    if (async)
                    {
                        await stream.FlushAsync(TestContext.Current.CancellationToken);
                    }
                    else
                    {
                        stream.Flush();
                    }
                }
            }
        }

        AssertForwardReader(output.ToArray(), files, new ArchiveReaderOptions { Password = password });
        AssertBclReader(output.ToArray(), files, password);
    }

    [Fact]
    public void Deflate_SmallestSize_IsNotLargerThanOptimal()
    {
        var logs = new StringBuilder();
        var random = new BZip2StreamTests.PseudoRandom(9);
        for (var i = 0; i < 4000; i++)
        {
            logs.Append("{\"timestamp\":\"2026-05-01T10:").Append((i / 60 % 60).ToString("00", CultureInfo.InvariantCulture)).Append(':').Append((i % 60).ToString("00", CultureInfo.InvariantCulture));
            logs.Append("Z\",\"level\":\"").Append(random.Next(10) is 0 ? "Warning" : "Information").Append("\",\"message\":\"Request finished\",\"traceId\":\"");
            logs.Append(random.Next(int.MaxValue).ToString("x8", CultureInfo.InvariantCulture)).Append(random.Next(int.MaxValue).ToString("x8", CultureInfo.InvariantCulture));
            logs.Append("\",\"elapsed\":").Append(random.Next(5000)).Append("}\n");
        }

        var json = Encoding.UTF8.GetBytes(logs.ToString());
        foreach (var content in new[] { json, json[..1000], json[..100], "small"u8.ToArray(), [42], new byte[3_000_000], Ppmd7Tests.CreateRandomData(500_000, seed: 5), File.ReadAllBytes(typeof(ZipArchive).Assembly.Location) })
        {
            var files = new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["file"] = content };
            var optimal = Write(files, new ZipCompressionOptions { CompressionLevel = CompressionLevel.Optimal }, seekable: true);
            var smallest = Write(files, new ZipCompressionOptions { CompressionLevel = CompressionLevel.SmallestSize }, seekable: true);

            // The choices of the encoders differ by a few bytes on short or uniform data
            Assert.InRange(smallest.Length, 0, optimal.Length + 20);
            if (content == json)
            {
                Assert.InRange(smallest.Length, 0, (int)(optimal.Length * 0.95));
            }
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Deflate_SmallestSize_FailedWrite(bool seekable)
    {
        // The failure is the one of a write of the compressed data, or the one of the end of the entry
        foreach (var length in new[] { 1000, 1_500_000 })
        {
            var failure = new IOException("The disk is full.");
            using var output = new FailingStream(seekable, maxLength: 60, failure);
            var exception = Assert.Throws<IOException>(() =>
            {
                using var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true, readerOptions: null, new ZipCompressionOptions { CompressionLevel = CompressionLevel.SmallestSize });
                using var stream = archive.CreateEntry("file").Open();
                stream.Write(Ppmd7Tests.CreateRandomData(length, seed: 1));
            });

            Assert.Same(failure, exception);
            Assert.False(output.ToArray().AsSpan().IndexOf("PK\u0005\u0006"u8) >= 0);
        }
    }

    [Theory]
    [MemberData(nameof(RoundTripCases))]
    public async Task RoundTrip_AsynchronousStream(ZipCompressionMethod method, ZipEncryption encryption, bool seekable)
    {
        var files = CreateFiles();
        using var output = new MemoryStream();
        var options = new ZipCompressionOptions { CompressionMethod = method, Password = encryption is ZipEncryption.None ? null : Password, Encryption = encryption };
        await using (var archive = await ZipArchive.CreateAsync(new ZipTestData.AsyncOnlyStream(output, seekable), ZipArchiveMode.Create, leaveOpen: true, compressionOptions: options, cancellationToken: TestContext.Current.CancellationToken))
        {
            archive.CreateEntry("empty directory/");
            foreach (var (name, content) in files)
            {
                await using var stream = await archive.CreateEntry(name).OpenAsync(TestContext.Current.CancellationToken);
                await stream.WriteAsync(content.AsMemory(0, content.Length / 2), TestContext.Current.CancellationToken);
                await stream.FlushAsync(TestContext.Current.CancellationToken);
                await stream.WriteAsync(content.AsMemory(content.Length / 2), TestContext.Current.CancellationToken);
            }

            archive.CreateEntry("not opened");
            archive.CreateEntry("last directory/");
        }

        using var result = new ZipArchive(new MemoryStream(output.ToArray()));
        Assert.Equal(["empty directory/", .. files.Keys, "not opened", "last directory/"], result.Entries.Select(entry => entry.FullName));
        AssertForwardReader(output.ToArray(), files, new ArchiveReaderOptions { Password = options.Password });
    }

    [Fact]
    public async Task Update_AsynchronousStream()
    {
        var files = CreateFiles();
        using var output = new MemoryStream();
        output.Write(Write(files, new ZipCompressionOptions(), seekable: false));
        await using (var archive = await ZipArchive.CreateAsync(new ZipTestData.AsyncOnlyStream(output, seekable: true), ZipArchiveMode.Update, leaveOpen: true, cancellationToken: TestContext.Current.CancellationToken))
        {
            archive.GetEntry("random.bin")!.Delete();
            archive.CreateEntry("new/");
            await using var stream = await archive.CreateEntry("new/file.txt").OpenAsync(TestContext.Current.CancellationToken);
            await stream.WriteAsync("new"u8.ToArray(), TestContext.Current.CancellationToken);
        }

        files.Remove("random.bin");
        files.Add("new/file.txt", "new"u8.ToArray());
        using var result = new ZipArchive(new MemoryStream(output.ToArray()));
        Assert.HasCount(files.Count + 2, result.Entries);
        AssertForwardReader(output.ToArray(), files, new ArchiveReaderOptions());
    }

    [Theory]
    [InlineData(ZipCompressionMethod.Stored, ZipEncryption.None)]
    [InlineData(ZipCompressionMethod.Deflate, ZipEncryption.None)]
    [InlineData(ZipCompressionMethod.Deflate, ZipEncryption.Aes256)]
    public void LargeEntry_NonSeekableStreams_ContentIsNotBuffered(ZipCompressionMethod method, ZipEncryption encryption)
    {
        var chunk = ZipTestData.CreateLargeEntryChunk();
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.zip");
        try
        {
            var options = new ZipCompressionOptions
            {
                CompressionMethod = method,
                CompressionLevel = CompressionLevel.Fastest,
                Password = encryption is ZipEncryption.None ? null : Password,
                Encryption = encryption,
            };
            var before = GC.GetAllocatedBytesForCurrentThread();
            using (var archive = new ZipArchive(ZipTestData.CreateNonSeekableWriteStream(File.Create(path)), ZipArchiveMode.Create, leaveOpen: false, readerOptions: null, options))
            {
                using var stream = archive.CreateEntry("large.bin").Open();
                ZipTestData.WriteLargeEntry(stream, chunk);
            }

            Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, ZipTestData.LargeEntryMaxAllocatedBytes);

            // The compressed entry does not fit in the allowance either
            Assert.True(new FileInfo(path).Length > ZipTestData.LargeEntryMaxAllocatedBytes);

            var buffer = new byte[81920];
            before = GC.GetAllocatedBytesForCurrentThread();
            using (var reader = ArchiveReader.Create(ZipTestData.CreateForwardOnlyStream(File.OpenRead(path), maxRead: 0), new ArchiveReaderOptions { Password = Password }))
            {
                Assert.True(reader.MoveToNextEntry());
                using (var stream = reader.OpenEntryStream())
                {
                    var (length, crc) = ZipTestData.ReadLargeEntry(stream, buffer);
                    Assert.Equal((long)ZipTestData.LargeEntryChunkLength * ZipTestData.LargeEntryChunkCount, length);
                    Assert.Equal(ZipTestData.GetLargeEntryCrc(chunk), crc);
                }

                Assert.False(reader.MoveToNextEntry());
            }

            Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, ZipTestData.LargeEntryMaxAllocatedBytes);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Zip64_Always(bool seekable)
    {
        var files = CreateFiles();
        var data = Write(files, new ZipCompressionOptions { Zip64 = Zip64Mode.Always }, seekable);

        // The zip64 end of central directory record and its locator precede the end record
        Assert.Equal(0x07064B50u, BitConverter.ToUInt32(data, data.Length - 22 - 20));
        using (var archive = new ZipArchive(new MemoryStream(data)))
        {
            foreach (var (name, content) in files)
            {
                var entry = archive.GetEntry(name)!;
                Assert.True(entry.Info.HasZip64Extra);
                Assert.Equal(content, ZipTestData.ReadAll(entry.Open()));
            }
        }

        AssertForwardReader(data, files, new ArchiveReaderOptions());
        AssertBclReader(data, files, password: null);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task LastCommentEndsWithZip64Records(bool seekable, bool async)
    {
        // The position of the comment does not depend on its content
        var position = (await WriteArchiveAsync("comment")).AsSpan().LastIndexOf("comment"u8);
        var comment = Encoding.ASCII.GetString(ZipTestData.CreateNestedZip64Archive(position));
        var data = await WriteArchiveAsync(comment);
        Assert.Equal(position, data.AsSpan().LastIndexOf(Encoding.ASCII.GetBytes(comment)));
        AssertRealEntry(data, comment);

        async Task<byte[]> WriteArchiveAsync(string comment)
        {
            using var output = new MemoryStream();
            var archive = new ZipArchive(seekable ? output : ZipTestData.CreateNonSeekableWriteStream(output), ZipArchiveMode.Create, leaveOpen: true);
            var entry = archive.CreateEntry("real.txt", new ZipEntryOptions { CompressionMethod = ZipCompressionMethod.Stored, Comment = comment });
            if (async)
            {
                await using (var stream = await entry.OpenAsync(TestContext.Current.CancellationToken))
                {
                    await stream.WriteAsync("real"u8.ToArray(), TestContext.Current.CancellationToken);
                }

                await archive.DisposeAsync();
            }
            else
            {
                using (var stream = entry.Open())
                {
                    stream.Write("real"u8);
                }

                archive.Dispose();
            }

            return output.ToArray();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Update_LastCommentEndsWithZip64Records(bool async)
    {
        var original = ZipTestData.CreateArchiveWithNestedRecords(_ => [], inExtraField: false, zip64: false);
        var comment = Encoding.ASCII.GetString(ZipTestData.CreateNestedZip64Archive(original.Length - 22));
        var data = await UpdateAsync(original, archive => archive.GetEntry("real.txt")!.SetComment(comment), async);
        AssertRealEntry(data, comment);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Update_LastEntryEndsWithZip64Records(bool inExtraField, bool async)
    {
        // The zip64 records of the archive are after the ones in the last entry: the update keeps the entry, and the records
        var original = ZipTestData.CreateArchiveWithNestedRecords(ZipTestData.CreateNestedZip64Archive, inExtraField, zip64: true);
        AssertRealEntry(original, comment: null);
        AssertRealEntry(await UpdateAsync(original, archive => archive.Comment = "new comment", async), comment: null);
        AssertRealEntry(await UpdateAsync(original, archive => archive.GetEntry("real.txt")!.SetAttributes(FileAttributes.ReadOnly), async), comment: null);
        AssertRealEntry(await UpdateAsync(original, archive => archive.CreateEntry("new.txt").Delete(), async), comment: null);
    }

    [Fact]
    public void LastCommentContainsZip64LocatorSignature()
    {
        // The zip64 records are written only when the signature is where the readers look for it
        Assert.Equal(0x06064B50u, GetZip64Signature("PK\u0006\u0007 - not a locator"));
        Assert.NotEqual(0x06064B50u, GetZip64Signature("PK\u0006\u0007 - not a locator."));
        Assert.NotEqual(0x06064B50u, GetZip64Signature("PK\u0006\u0007 - not a locato"));

        static uint GetZip64Signature(string comment)
        {
            using var output = new MemoryStream();
            using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
            {
                using var stream = archive.CreateEntry("real.txt", new ZipEntryOptions { Comment = comment }).Open();
                stream.Write("real"u8);
            }

            var data = output.ToArray();
            AssertRealEntry(data, comment);
            return BitConverter.ToUInt32(data, data.Length - 22 - 20 - 56);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Update_LastExtraFieldAndCommentContainZip64LocatorSignature(bool async)
    {
        // The signature starts in the extra field, and ends in the comment
        var original = ZipTestData.CreateArchiveWithNestedRecords(_ => "...PK"u8.ToArray(), inExtraField: true, zip64: false);
        var comment = "\u0006\u0007 - not a locator";
        var data = await UpdateAsync(original, archive => archive.GetEntry("real.txt")!.SetComment(comment), async);
        Assert.Equal(0x06064B50u, BitConverter.ToUInt32(data, data.Length - 22 - 20 - 56));
        AssertRealEntry(data, comment);
    }

    [Fact]
    public void Update_DeleteAllEntries_PrependedDataEndWithZip64Records()
    {
        var original = ZipTestData.CreateArchiveWithNestedRecords(_ => [], inExtraField: false, zip64: false, prefix: ZipTestData.CreateNestedZip64Archive(0));
        using var stream = new MemoryStream();
        stream.Write(original);
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true))
        {
            Assert.Single(archive.Entries).Delete();
        }

        var data = stream.ToArray();
        using var result = new ZipArchive(new MemoryStream(data));
        Assert.Empty(result.Entries);
        using var bclArchive = new System.IO.Compression.ZipArchive(new MemoryStream(data), ZipArchiveMode.Read);
        Assert.Empty(bclArchive.Entries);
    }

    private static async Task<byte[]> UpdateAsync(byte[] data, Action<ZipArchive> update, bool async)
    {
        using var stream = new MemoryStream();
        stream.Write(data);
        var archive = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true);
        update(archive);
        if (async)
        {
            await archive.DisposeAsync();
        }
        else
        {
            archive.Dispose();
        }

        Assert.NotEqual(data, stream.ToArray());
        return stream.ToArray();
    }

    /// <summary>Checks that the only entry is "real.txt" for the readers, including one that looks for a zip64 locator first.</summary>
    private static void AssertRealEntry(byte[] data, string? comment)
    {
        using (var archive = new ZipArchive(new MemoryStream(data, writable: false)))
        {
            var entry = Assert.Single(archive.Entries);
            Assert.Equal("real.txt", entry.FullName);
            Assert.Equal("real"u8.ToArray(), ZipTestData.ReadAll(entry.Open()));
            if (comment is not null)
            {
                Assert.Equal(comment, entry.Comment);
            }
        }

        using (var archive = new System.IO.Compression.ZipArchive(new MemoryStream(data, writable: false), ZipArchiveMode.Read))
        {
            var entry = Assert.Single(archive.Entries);
            Assert.Equal("real.txt", entry.FullName);
            Assert.Equal("real"u8.ToArray(), ZipTestData.ReadAll(entry.Open()));
        }

        // The locator 20 bytes before the end record, if any, gives the position of the zip64 record right before it, which
        // has the values of the end record
        var end = data.AsSpan().LastIndexOf("PK\u0005\u0006"u8);
        if (BitConverter.ToUInt32(data, end - 20) is 0x07064B50)
        {
            var record = end - 20 - 56;
            Assert.Equal(record, BitConverter.ToInt64(data, end - 20 + 8));
            Assert.Equal(0x06064B50u, BitConverter.ToUInt32(data, record));
            Assert.Equal(1, BitConverter.ToInt64(data, record + 32));
            Assert.Equal(BitConverter.ToUInt32(data, end + 12), BitConverter.ToInt64(data, record + 40));
            Assert.Equal(BitConverter.ToUInt32(data, end + 16), BitConverter.ToInt64(data, record + 48));
            Assert.Equal(record, BitConverter.ToInt64(data, record + 40) + BitConverter.ToInt64(data, record + 48));
        }
    }

    [Fact]
    public void Zip64_Auto_SmallArchiveHasNoZip64()
    {
        var data = Write(CreateFiles(), new ZipCompressionOptions(), seekable: true);
        Assert.Equal(0x06054B50u, BitConverter.ToUInt32(data, data.Length - 22));
        Assert.NotEqual(0x07064B50u, BitConverter.ToUInt32(data, data.Length - 22 - 20));
        using var archive = new ZipArchive(new MemoryStream(data));
        Assert.All(archive.Entries, entry => Assert.False(entry.Info.HasZip64Extra));
    }

    [Fact]
    public void Metadata_RoundTrip()
    {
        var time = new DateTimeOffset(2024, 5, 6, 7, 8, 10, TimeSpan.FromHours(2));
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            archive.Comment = "Archive comment é";
            var file = archive.CreateEntry("café/日本.txt", new ZipEntryOptions
            {
                LastWriteTime = time,
                UnixFileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead,
                Comment = "Entry comment ü",
            });
            using (var stream = file.Open())
            {
                stream.Write("Unicode"u8);
            }

            var dos = archive.CreateEntry("dos.txt", new ZipEntryOptions { LastWriteTime = time, Attributes = FileAttributes.ReadOnly | FileAttributes.Archive });
            dos.SetComment("set after");
            archive.CreateEntry("directory/", new ZipEntryOptions { UnixFileMode = (UnixFileMode)0x1ED });
            archive.CreateSymbolicLinkEntry("link", "café/日本.txt");

            var late = archive.CreateEntry("late.txt");
            late.SetLastWriteTime(time);
            late.SetUnixFileMode(UnixFileMode.UserExecute | UnixFileMode.UserRead);
            using (var stream = late.Open())
            {
                Assert.Throws<InvalidOperationException>(() => late.SetLastWriteTime(time));
            }

            late.SetComment("comment after the content");
        }

        output.Position = 0;
        using (var archive = new ZipArchive(output, ZipArchiveMode.Read, leaveOpen: true))
        {
            Assert.Equal("Archive comment é", archive.Comment);
            var file = archive.GetEntry("café/日本.txt")!;
            Assert.Equal(time, file.LastWriteTime);
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead, file.UnixFileMode);
            Assert.Equal(3 << 8, file.VersionMadeBy & 0xFF00);
            Assert.Equal("Entry comment ü", file.Comment);
            Assert.Equal(0x800, file.GeneralPurposeFlags & 0x800);
            Assert.Equal("Unicode"u8.ToArray(), ZipTestData.ReadAll(file.Open()));

            var dos = archive.GetEntry("dos.txt")!;
            Assert.Equal(FileAttributes.ReadOnly | FileAttributes.Archive, dos.Attributes);
            Assert.Null(dos.UnixFileMode);
            Assert.Equal("set after", dos.Comment);
            Assert.Equal(0, dos.Length);
            Assert.Equal(0, dos.GeneralPurposeFlags & 0x800);

            var directory = archive.GetEntry("directory/")!;
            Assert.True(directory.IsDirectory);
            Assert.Equal((UnixFileMode)0x1ED, directory.UnixFileMode);
            Assert.Equal(0x4000, (directory.ExternalAttributes >> 16) & 0xF000);

            var link = archive.GetEntry("link")!;
            Assert.Equal("café/日本.txt", link.LinkTarget);
            Assert.Equal((UnixFileMode)0x1FF, link.UnixFileMode);

            var late = archive.GetEntry("late.txt")!;
            Assert.Equal(time, late.LastWriteTime);
            Assert.Equal(UnixFileMode.UserExecute | UnixFileMode.UserRead, late.UnixFileMode);
            Assert.Equal("comment after the content", late.Comment);

            // The MS-DOS time is the local time, as ZipArchive writes it
            Assert.Equal(time.ToLocalTime().DateTime.AddTicks(-(time.ToLocalTime().DateTime.Ticks % TimeSpan.TicksPerSecond)), ZipEntryInfo.DecodeDosTime(late.Info.DosDate, late.Info.DosTime)!.Value.DateTime);
        }

        output.Position = 0;
        using (var bcl = new System.IO.Compression.ZipArchive(output, ZipArchiveMode.Read, leaveOpen: true))
        {
            Assert.Equal(time.ToLocalTime().DateTime, bcl.GetEntry("late.txt")!.LastWriteTime.DateTime);
            Assert.Equal("Unicode"u8.ToArray(), ZipTestData.ReadAll(bcl.GetEntry("café/日本.txt")!.Open()));
        }
    }

    [Fact]
    public void Times_OutOfTheMsDosRange()
    {
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            archive.CreateEntry("old.txt", new ZipEntryOptions { LastWriteTime = new DateTimeOffset(1970, 1, 2, 0, 0, 0, TimeSpan.Zero) });
            archive.CreateEntry("far.txt", new ZipEntryOptions { LastWriteTime = new DateTimeOffset(2200, 1, 2, 0, 0, 0, TimeSpan.Zero) });
        }

        output.Position = 0;
        using var result = new ZipArchive(output);

        // The extended timestamp has the time; the MS-DOS time is clamped
        Assert.Equal(new DateTimeOffset(1970, 1, 2, 0, 0, 0, TimeSpan.Zero), result.GetEntry("old.txt")!.LastWriteTime);
        Assert.Equal(new DateTime(1980, 1, 1), ZipEntryInfo.DecodeDosTime(result.GetEntry("old.txt")!.Info.DosDate, result.GetEntry("old.txt")!.Info.DosTime)!.Value.DateTime);
        Assert.Equal(new DateTime(2107, 12, 31, 23, 59, 58), ZipEntryInfo.DecodeDosTime(result.GetEntry("far.txt")!.Info.DosDate, result.GetEntry("far.txt")!.Info.DosTime)!.Value.DateTime);
    }

    [Fact]
    public void Entries_NotOpenedAreEmptyFiles()
    {
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(ZipTestData.CreateNonSeekableWriteStream(output), ZipArchiveMode.Create, leaveOpen: true, readerOptions: null, new ZipCompressionOptions { Password = Password }))
        {
            archive.CreateEntry("a.txt");
            archive.CreateEntry("b.txt");
        }

        using var result = new ZipArchive(new MemoryStream(output.ToArray()), ZipArchiveMode.Read, leaveOpen: false, new ArchiveReaderOptions { Password = Password }, compressionOptions: null);
        Assert.Equal(["a.txt", "b.txt"], result.Entries.Select(entry => entry.FullName));
        Assert.All(result.Entries, entry => Assert.Empty(ZipTestData.ReadAll(entry.Open())));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(8)]
    public void ForwardOnlyReader_StoredContentThatStartsWithADescriptorAndAnEndOfCentralDirectory(int extraZeros)
    {
        // The zeros are the descriptor of an empty content, with sizes of 4 or 8 bytes. An end of central directory record never
        // follows an entry: the central directory is before it
        byte[] content = [.. new byte[12 + extraZeros], .. "PK"u8, 5, 6, .. new byte[18]];
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(ZipTestData.CreateNonSeekableWriteStream(output), ZipArchiveMode.Create, leaveOpen: true, readerOptions: null, new ZipCompressionOptions { CompressionMethod = ZipCompressionMethod.Stored }))
        {
            using (var stream = archive.CreateEntry("empty.zip").Open())
            {
                stream.Write(content);
            }

            using (var stream = archive.CreateEntry("next.txt").Open())
            {
                stream.Write("next"u8);
            }
        }

        using var reader = ArchiveReader.Create(ZipTestData.CreateForwardOnlyStream(output.ToArray(), 7));
        Assert.True(reader.MoveToNextEntry());
        Assert.Equal(content, ZipTestData.ReadAll(reader.OpenEntryStream()));
        Assert.True(reader.MoveToNextEntry());
        Assert.Equal("next"u8.ToArray(), ZipTestData.ReadAll(reader.OpenEntryStream()));
        Assert.False(reader.MoveToNextEntry());
    }

    [Fact]
    public void ForwardOnlyReader_StoredContentThatLooksLikeTheDescriptorOfAnEmptyContent()
    {
        // 12 zero bytes are the descriptor of an empty content (a CRC-32 and sizes of 0), followed by the signature of the
        // descriptor of the entry: the content is read to the descriptor, not to the zeros
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(ZipTestData.CreateNonSeekableWriteStream(output), ZipArchiveMode.Create, leaveOpen: true, readerOptions: null, new ZipCompressionOptions { CompressionMethod = ZipCompressionMethod.Stored }))
        {
            using (var stream = archive.CreateEntry("zeros.bin").Open())
            {
                stream.Write(new byte[12]);
            }

            using (var stream = archive.CreateEntry("next.txt").Open())
            {
                stream.Write("next"u8);
            }
        }

        using var reader = ArchiveReader.Create(ZipTestData.CreateForwardOnlyStream(output.ToArray(), 7));
        Assert.True(reader.MoveToNextEntry());
        Assert.Equal(new byte[12], ZipTestData.ReadAll(reader.OpenEntryStream()));
        Assert.True(reader.MoveToNextEntry());
        Assert.Equal("next"u8.ToArray(), ZipTestData.ReadAll(reader.OpenEntryStream()));
        Assert.False(reader.MoveToNextEntry());
    }

    [Fact]
    public void Errors()
    {
        using var archive = new ZipArchive(new MemoryStream(), ZipArchiveMode.Create);
        var entry = archive.CreateEntry("a.txt");
        using (var stream = entry.Open())
        {
            Assert.Throws<InvalidOperationException>(() => archive.CreateEntry("b.txt"));
        }

        Assert.Throws<IOException>(() => entry.Open());
        Assert.Throws<NotSupportedException>(() => archive.CreateEntry("c.txt", new ZipEntryOptions { CompressionMethod = ZipCompressionMethod.Deflate64 }));
        Assert.Throws<NotSupportedException>(() => archive.CreateEntry("c.txt", new ZipEntryOptions { CompressionMethod = ZipCompressionMethod.Implode }));
        Assert.Throws<ArgumentException>(() => archive.CreateEntry("c.txt", new ZipEntryOptions { Password = "p", Encryption = ZipEncryption.Unsupported }));
        Assert.Throws<NotSupportedException>(() => entry.Delete());
        Assert.Throws<InvalidOperationException>(() => archive.CreateEntry("dir/").Open());
#if !NET11_0_OR_GREATER
        Assert.Throws<NotSupportedException>(() => archive.CreateEntry("c.txt", new ZipEntryOptions { CompressionMethod = ZipCompressionMethod.Zstandard }));
#endif

        using var read = new ZipArchive(new MemoryStream(Write(CreateFiles(), new ZipCompressionOptions(), seekable: true)));
        Assert.Throws<NotSupportedException>(() => read.CreateEntry("x"));
        Assert.Throws<NotSupportedException>(() => read.Comment = "x");
        Assert.Throws<NotSupportedException>(() => read.Entries[0].SetComment("x"));
    }

    public static TheoryData<bool, bool, int> FailedWriteCases()
    {
        // A local header is written after 0 byte, the content of an entry after 60 bytes, a data descriptor or an updated
        // local header after 20,000 bytes, and the central directory after 41,000 bytes
        var data = new TheoryData<bool, bool, int>();
        foreach (var length in new[] { 0, 60, 5000, 20_050, 30_000 })
        {
            data.Add(true, true, length);
            data.Add(true, false, length);
            data.Add(false, true, length);
            data.Add(false, false, length);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(FailedWriteCases))]
    public async Task FailedWrite_ThrowsTheOriginalException(bool async, bool seekable, int maxLength)
    {
        // The stream fails once: the next writes would succeed, and must not make the archive look valid
        var failure = new IOException("The disk is full.");
        using var output = new FailingStream(seekable, maxLength, failure);
        var exception = await Assert.ThrowsAsync<IOException>(async () =>
        {
            var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true, readerOptions: null, new ZipCompressionOptions { CompressionMethod = ZipCompressionMethod.Stored });
            await using (async ? archive : null)
            using (async ? null : archive)
            {
                for (var i = 0; i < 2; i++)
                {
                    // The writer still has data when the stream fails, and writes them when it is disposed
                    var writer = new StreamWriter(archive.CreateEntry("file" + i).Open());
                    await using (async ? writer : null)
                    using (async ? null : writer)
                    {
                        for (var j = 0; j < 20; j++)
                        {
                            var text = new string('a', 1001);
                            if (async)
                            {
                                await writer.WriteAsync(text);
                            }
                            else
                            {
                                writer.Write(text);
                            }
                        }
                    }
                }
            }
        });

        Assert.Same(failure, exception);
        Assert.False(output.ToArray().AsSpan().IndexOf("PK\u0001\u0002"u8) >= 0);
        Assert.False(output.ToArray().AsSpan().IndexOf("PK\u0005\u0006"u8) >= 0);
    }

    [Fact]
    public void FailedWrite_NextOperations()
    {
        var failure = new IOException("The disk is full.");
        using var output = new FailingStream(seekable: true, maxLength: 10, failure);
        var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        var stream = archive.CreateEntry("a", new ZipEntryOptions { CompressionMethod = ZipCompressionMethod.Stored }).Open();
        Assert.Same(failure, Assert.Throws<IOException>(() => stream.Write("content"u8)));
        Assert.Same(failure, Assert.Throws<IOException>(() => stream.Write("content"u8)));
        Assert.Same(failure, Assert.Throws<IOException>(() => stream.Flush()));
        stream.Dispose();
        var exception = Assert.Throws<IOException>(() => archive.CreateEntry("b"));
        Assert.Same(failure, exception.InnerException);
        archive.Dispose();
        Assert.False(output.ToArray().AsSpan().IndexOf("PK\u0005\u0006"u8) >= 0);
    }

    [Fact, RunIf(TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    public async Task CreateEntryFromFileAsync_SymbolicLink_Canceled()
    {
        var root = Directory.CreateTempSubdirectory("mfc-zip-").FullName;
        try
        {
            var path = Path.Combine(root, "link");
            File.CreateSymbolicLink(path, "target.txt");
            using var output = new MemoryStream();
            await using (var archive = await ZipArchive.CreateAsync(output, ZipArchiveMode.Create, leaveOpen: true, cancellationToken: TestContext.Current.CancellationToken))
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await archive.CreateEntryFromFileAsync(path, "canceled", cancellationToken: new CancellationToken(canceled: true)));
                Assert.Empty(archive.Entries);
                await archive.CreateEntryFromFileAsync(path, "link", cancellationToken: TestContext.Current.CancellationToken);
            }

            using var result = new ZipArchive(new MemoryStream(output.ToArray()));
            var entry = Assert.Single(result.Entries);
            Assert.Equal("link", entry.FullName);
            Assert.Equal("target.txt", entry.LinkTarget);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CreateEntryFromFileAsync_Canceled(bool seekable)
    {
        // The token is canceled after the first write of the content, before the next read of the file
        var root = Directory.CreateTempSubdirectory("mfc-zip-").FullName;
        try
        {
            var path = Path.Combine(root, "file.bin");
            await File.WriteAllBytesAsync(path, Ppmd7Tests.CreateRandomData(1_000_000, seed: 1), TestContext.Current.CancellationToken);
            using var cancellation = new CancellationTokenSource();
            using var output = new MemoryStream();
            var stream = new ZipTestData.AsyncOnlyStream(output, seekable);
            await using (var archive = await ZipArchive.CreateAsync(stream, ZipArchiveMode.Create, leaveOpen: true, cancellationToken: TestContext.Current.CancellationToken))
            {
                await using (var first = await archive.CreateEntry("first").OpenAsync(TestContext.Current.CancellationToken))
                {
                    await first.WriteAsync("first"u8.ToArray(), TestContext.Current.CancellationToken);
                }

                Assert.NotNull(archive.GetEntry("first"));
                stream.Written = cancellation.Cancel;
                await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await archive.CreateEntryFromFileAsync(path, "file.bin", cancellationToken: cancellation.Token));
                stream.Written = null;
                if (seekable)
                {
                    // The entry is removed, and the archive is still valid
                    Assert.HasCount(1, archive.Entries);
                    Assert.Null(archive.GetEntry("file.bin"));
                    await archive.CreateEntryFromFileAsync(path, "again.bin", cancellationToken: TestContext.Current.CancellationToken);
                }
                else
                {
                    Assert.Throws<IOException>(() => archive.CreateEntry("next"));
                }
            }

            if (seekable)
            {
                using var result = new ZipArchive(new MemoryStream(output.ToArray()));
                Assert.Equal(["first", "again.bin"], result.Entries.Select(entry => entry.FullName));
                Assert.Equal(await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken), ZipTestData.ReadAll(result.Entries[1].Open()));
                Assert.HasCount(result.Entries.Count, ZipLegacyMethodsTests.ReadLocalEntries(WriteTemporaryFile(root, output.ToArray())));
            }
            else
            {
                Assert.Throws<InvalidDataException>(() => new ZipArchive(new MemoryStream(output.ToArray())));
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }

        static string WriteTemporaryFile(string root, byte[] data)
        {
            var path = Path.Combine(root, "archive.zip");
            File.WriteAllBytes(path, data);
            return path;
        }
    }

    [Theory]
    [InlineData("comment")]
    [InlineData("é")]
    [InlineData("日本")]
    [InlineData("├⌐ is é when it is read as UTF-8")]
    [InlineData("ÇüÇ")]
    [InlineData("")]
    public void Comment_RoundTrip(string comment)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            archive.Comment = comment;
        }

        stream.Position = 0;
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true))
        {
            Assert.Equal(comment, archive.Comment);
            archive.CreateEntry("a");
        }

        stream.Position = 0;
        using var result = new ZipArchive(stream);
        Assert.HasCount(1, result.Entries);
        Assert.Equal(comment, result.Comment);
    }

    [Fact]
    public void Update_KeepsTheBytesOfTheComment()
    {
        // The comment is in an encoding that the options do not give
        byte[] comment = [0x93, 0xFA, 0x96, 0x7B, 0xC3, 0xA9];
        var data = Write(CreateFiles(), new ZipCompressionOptions(), seekable: true);
        data[^2] = (byte)comment.Length;
        using var stream = new MemoryStream();
        stream.Write([.. data, .. comment]);
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true, new ArchiveReaderOptions { EntryNameEncoding = Encoding.ASCII }, compressionOptions: null))
        {
            archive.CreateEntry("a");
        }

        Assert.Equal(comment, stream.ToArray()[^comment.Length..]);
    }

    [Fact]
    public void EmptyPassword()
    {
        Assert.Throws<ArgumentException>(() => new ZipArchive(new MemoryStream(), ZipArchiveMode.Create, leaveOpen: false, readerOptions: null, new ZipCompressionOptions { Password = "" }));
        using (var archive = new ZipArchive(new MemoryStream(), ZipArchiveMode.Create, leaveOpen: false, readerOptions: null, new ZipCompressionOptions { Password = "", Encryption = ZipEncryption.None }))
        {
            Assert.False(archive.CreateEntry("a").IsEncrypted);
        }

        // An entry can opt out of the encryption of the archive
        using (var archive = new ZipArchive(new MemoryStream(), ZipArchiveMode.Create, leaveOpen: false, readerOptions: null, new ZipCompressionOptions { Password = Password }))
        {
            Assert.True(archive.CreateEntry("a").IsEncrypted);
            Assert.False(archive.CreateEntry("b", new ZipEntryOptions { Password = "" }).IsEncrypted);
        }

        // An existing file is not truncated
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "content");
            Assert.Throws<ArgumentException>(() => ZipFile.Open(path, ZipArchiveMode.Create, readerOptions: null, new ZipCompressionOptions { Password = "" }));
            Assert.Equal("content", File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ZipFile_Update_ReplacesTheFile(bool async)
    {
        var root = Directory.CreateTempSubdirectory("mfc-zip-").FullName;
        try
        {
            var files = CreateFiles();
            var path = Path.Combine(root, "archive.zip");
            await File.WriteAllBytesAsync(path, Write(files, new ZipCompressionOptions(), seekable: true), TestContext.Current.CancellationToken);
            const UnixFileMode Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.OtherWrite;
            var openedPath = path;
            if (!OperatingSystem.IsWindows())
            {
                // The write permissions of the group and of the others are in the usual umask
                File.SetUnixFileMode(path, Mode);
                openedPath = Path.Combine(root, "link.zip");
                File.CreateSymbolicLink(openedPath, "archive.zip");
            }

            if (async)
            {
                await using var archive = await ZipFile.OpenAsync(openedPath, ZipArchiveMode.Update, cancellationToken: TestContext.Current.CancellationToken);
                archive.GetEntry("text.txt")!.Delete();
            }
            else
            {
                using var archive = ZipFile.Open(openedPath, ZipArchiveMode.Update);
                archive.GetEntry("text.txt")!.Delete();
            }

            files.Remove("text.txt");
            AssertForwardReader(await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken), files, new ArchiveReaderOptions());
            if (OperatingSystem.IsWindows())
            {
                Assert.Equal([path], Directory.GetFiles(root));
            }
            else
            {
                Assert.Equal([path, openedPath], Directory.GetFiles(root).Order(StringComparer.Ordinal));
                Assert.Equal(Mode, File.GetUnixFileMode(path));
                Assert.Equal("archive.zip", new FileInfo(openedPath).LinkTarget);
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ZipFile_Update_Failure_KeepsTheFile()
    {
        var root = Directory.CreateTempSubdirectory("mfc-zip-").FullName;
        try
        {
            // The local header of an entry, which the update copies after the other ones, is not valid
            var path = Path.Combine(root, "archive.zip");
            var data = Write(CreateFiles(), new ZipCompressionOptions(), seekable: true);
            data[data.AsSpan().LastIndexOf("PK\u0003\u0004"u8)] = 0;
            File.WriteAllBytes(path, data);
            using var archive = ZipFile.Open(path, ZipArchiveMode.Update);
            archive.GetEntry("text.txt")!.Delete();
            Assert.Throws<InvalidDataException>(archive.Dispose);
            Assert.Equal(data, File.ReadAllBytes(path));
            Assert.Equal([path], Directory.GetFiles(root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Create_Abort(bool async, bool seekable)
    {
        using var stream = new FailingStream(seekable, maxLength: long.MaxValue, new IOException());
        var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
        var files = CreateFiles();
        using (var content = archive.CreateEntry("a.bin").Open())
        {
            content.Write(files["random.bin"]);
        }

        var notOpened = archive.CreateEntry("not-opened.txt");
        var open = archive.CreateEntry("b.bin").Open();
        open.Write(files["random.bin"]);
        archive.Abort();
        archive.Abort();
        var expected = stream.ToArray();
        Assert.Throws<InvalidOperationException>(() => open.Write(files["random.bin"]));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await open.WriteAsync(files["random.bin"]));
        Assert.Throws<InvalidOperationException>(open.Flush);
        Assert.Throws<InvalidOperationException>(() => archive.CreateEntry("c.txt"));
        Assert.Throws<InvalidOperationException>(() => archive.CreateEntry("directory/"));
        if (async)
        {
            await open.DisposeAsync();
            Assert.Throws<InvalidOperationException>(notOpened.Open);
            await archive.DisposeAsync();
        }
        else
        {
            // The archive releases the stream of the entry
            archive.Dispose();
            open.Dispose();
        }

        Assert.Throws<ObjectDisposedException>(archive.Abort);
        Assert.Equal(expected, stream.ToArray());
        Assert.Throws<InvalidDataException>(() => new ZipArchive(new MemoryStream(expected)));
    }

    [Fact]
    public void Abort_ReadMode()
    {
        using var archive = new ZipArchive(new MemoryStream(Write(CreateFiles(), new ZipCompressionOptions(), seekable: true)));
        Assert.Throws<NotSupportedException>(archive.Abort);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Update_Abort_KeepsTheStream(bool createsEntry)
    {
        var data = Write(CreateFiles(), new ZipCompressionOptions(), seekable: true);
        using var stream = new WriteCountingStream(data);
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true))
        {
            archive.GetEntry("text.txt")!.Delete();
            if (createsEntry)
            {
                using var content = archive.CreateEntry("new.txt").Open();
                content.Write("new"u8);
            }

            archive.Abort();
            Assert.Throws<InvalidOperationException>(() => archive.CreateEntry("other.txt"));

            // The entries can still be read
            Assert.Equal("small"u8.ToArray(), ZipTestData.ReadAll(archive.GetEntry("small.txt")!.Open()));
        }

        Assert.Equal(0, stream.WriteCount);
        Assert.Equal(data, stream.ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ZipFile_Open_ReplacesTheFileOnceItIsComplete(bool async)
    {
        var root = Directory.CreateTempSubdirectory("mfc-zip-").FullName;
        try
        {
            var path = Path.Combine(root, "archive.zip");
            foreach (var mode in new[] { ZipArchiveMode.Update, ZipArchiveMode.Create, ZipArchiveMode.Create, ZipArchiveMode.Update })
            {
                const UnixFileMode Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupWrite;
                var previous = File.Exists(path) ? File.ReadAllBytes(path) : null;
                if (previous is not null && !OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(path, Mode);
                }

                // An aborted archive leaves the previous file, and no other file
                await WriteArchive(mode, abort: true);
                Assert.Equal(previous is null ? [] : [path], Directory.GetFiles(root));
                if (previous is not null)
                {
                    Assert.Equal(previous, File.ReadAllBytes(path));
                }

                await WriteArchive(mode, abort: false);
                Assert.Equal([path], Directory.GetFiles(root));
                using (var archive = ZipFile.OpenRead(path))
                {
                    Assert.Equal("a.txt", Assert.Single(archive.Entries).FullName);
                }

                if (previous is not null && !OperatingSystem.IsWindows())
                {
                    Assert.Equal(Mode, File.GetUnixFileMode(path));
                }

                // The next mode starts without a file too
                if (mode is ZipArchiveMode.Update && previous is null)
                {
                    File.Delete(path);
                }
            }

            async Task WriteArchive(ZipArchiveMode mode, bool abort)
            {
                if (async)
                {
                    await using var archive = await ZipFile.OpenAsync(path, mode, cancellationToken: TestContext.Current.CancellationToken);
                    AddEntry(archive, abort);
                }
                else
                {
                    using var archive = ZipFile.Open(path, mode);
                    AddEntry(archive, abort);
                }
            }

            static void AddEntry(ZipArchive archive, bool abort)
            {
                if (archive.Mode is ZipArchiveMode.Update)
                {
                    archive.GetEntry("a.txt")?.Delete();
                }

                using (var content = archive.CreateEntry("a.txt").Open())
                {
                    content.Write("content"u8);
                }

                if (abort)
                {
                    archive.Abort();
                }
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(ZipArchiveMode.Create)]
    [InlineData(ZipArchiveMode.Update)]
    public void ZipFile_Open_SymbolicLinkAndReadOnlyDirectory(ZipArchiveMode mode)
    {
        // The permissions and the links need Unix
        if (OperatingSystem.IsWindows())
            return;

        var root = Directory.CreateTempSubdirectory("mfc-zip-").FullName;
        var target = Directory.CreateDirectory(Path.Combine(root, "target")).FullName;
        try
        {
            var path = Path.Combine(target, "archive.zip");
            var link = Path.Combine(root, "link.zip");
            File.WriteAllBytes(path, []);
            File.CreateSymbolicLink(link, "target/archive.zip");
            using (var archive = ZipFile.Open(link, mode))
            {
                archive.CreateEntry("a.txt");
            }

            Assert.NotNull(new FileInfo(link).LinkTarget);
            using (var archive = ZipFile.OpenRead(path))
            {
                Assert.Equal("a.txt", Assert.Single(archive.Entries).FullName);
            }

            // The file can be written, but not replaced (the permissions do not apply to root)
            File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            using (var archive = ZipFile.Open(path, mode))
            {
                archive.CreateEntry("b.txt");
            }

            using (var archive = ZipFile.OpenRead(path))
            {
                Assert.Equal("b.txt", archive.Entries[^1].FullName);
            }
        }
        finally
        {
            File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ZipFile_Open_InvalidPath()
    {
        var root = Directory.CreateTempSubdirectory("mfc-zip-").FullName;
        try
        {
            // The path of a directory is rejected before anything is written
            Assert.Throws<UnauthorizedAccessException>(() => ZipFile.Open(root, ZipArchiveMode.Create));
            Assert.Throws<DirectoryNotFoundException>(() => ZipFile.Open(Path.Combine(root, "missing", "archive.zip"), ZipArchiveMode.Create));
            Assert.Throws<ArgumentOutOfRangeException>(() => ZipFile.Open(Path.Combine(root, "archive.zip"), (ZipArchiveMode)42));
            Assert.Empty(Directory.GetFileSystemEntries(root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ZipFile_Open_Device()
    {
        if (OperatingSystem.IsWindows())
            return;

        using (var archive = ZipFile.Open("/dev/null", ZipArchiveMode.Create))
        {
            using var content = archive.CreateEntry("a.txt").Open();
            content.Write("content"u8);
        }

        Assert.Empty(File.ReadAllBytes("/dev/null"));
        Assert.Empty(Directory.GetFiles("/dev", ".mfc-*"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CreateFromDirectory_DestinationInTheSource(bool async)
    {
        var root = Directory.CreateTempSubdirectory("mfc-zip-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(root, "a.txt"), "a");
            var path = Path.Combine(root, "archive.zip");
            for (var i = 0; i < 2; i++)
            {
                if (async)
                {
                    await ZipFile.CreateFromDirectoryAsync(root, path, cancellationToken: TestContext.Current.CancellationToken);
                }
                else
                {
                    ZipFile.CreateFromDirectory(root, path);
                }

                using var archive = ZipFile.OpenRead(path);
                Assert.Equal("a.txt", Assert.Single(archive.Entries).FullName);
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CreateFromDirectory_DestinationInTheSource_SimilarNames(bool archiveExists)
    {
        var root = Directory.CreateTempSubdirectory("mfc-").FullName;
        try
        {
            var source = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
            var sub = Directory.CreateDirectory(Path.Combine(source, "sub")).FullName;
            var archivePath = Path.Combine(source, "archive.zip");
            File.WriteAllText(Path.Combine(sub, "archive.zip"), "another file");
            File.WriteAllText(Path.Combine(source, "ARCHIVE.zip"), "another file, or the archive");
            var isCaseSensitive = !File.Exists(archivePath);
            if (archiveExists)
            {
                File.WriteAllText(archivePath, "previous archive");
            }

            ZipFile.CreateFromDirectory(source, archivePath);
            using var archive = ZipFile.OpenRead(archivePath);
            string[] expected = isCaseSensitive ? ["ARCHIVE.zip", "sub/", "sub/archive.zip"] : ["sub/", "sub/archive.zip"];
            Assert.Equal(expected, archive.Entries.Select(GetName).Order(StringComparer.Ordinal));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }

        static string GetName(ArchiveEntry entry) => entry.IsDirectory ? entry.FullName.TrimEnd('/') + "/" : entry.FullName;
    }

    [Fact]
    public void CreateFromDirectory_DestinationInTheSource_Links()
    {
        // Creating a link needs a privilege on Windows
        if (OperatingSystem.IsWindows())
            return;

        var root = Directory.CreateTempSubdirectory("mfc-").FullName;
        try
        {
            var source = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
            File.WriteAllText(Path.Combine(source, "a.txt"), "a");
            var archivePath = Path.Combine(source, "archive.zip");
            ZipFile.CreateFromDirectory(source, archivePath);

            // The path of the archive goes through a link to the directory
            var directoryLink = Path.Combine(root, "link");
            Directory.CreateSymbolicLink(directoryLink, source);
            ZipFile.CreateFromDirectory(source, Path.Combine(directoryLink, "archive.zip"));
            AssertEntries();

            // The path of the archive is a link to a file that has another name
            var fileLink = Path.Combine(root, "latest.zip");
            File.CreateSymbolicLink(fileLink, archivePath);
            ZipFile.CreateFromDirectory(source, fileLink);
            AssertEntries();

            void AssertEntries()
            {
                using var archive = ZipFile.OpenRead(archivePath);
                Assert.Equal("a.txt", Assert.Single(archive.Entries).FullName);
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CreateFromDirectory_LockedFile_KeepsThePreviousArchive(bool async)
    {
        var root = Directory.CreateTempSubdirectory("mfc-zip-").FullName;
        try
        {
            var source = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
            File.WriteAllText(Path.Combine(source, "a.txt"), "a");
            File.WriteAllText(Path.Combine(source, "b.txt"), "b");
            var path = Path.Combine(root, "archive.zip");
            ZipFile.CreateFromDirectory(source, path);
            var expected = File.ReadAllBytes(path);
            using (new FileStream(Path.Combine(source, "b.txt"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                if (async)
                {
                    await Assert.ThrowsAsync<IOException>(() => ZipFile.CreateFromDirectoryAsync(source, path, cancellationToken: TestContext.Current.CancellationToken));
                }
                else
                {
                    Assert.Throws<IOException>(() => ZipFile.CreateFromDirectory(source, path));
                }
            }

            Assert.Equal(expected, File.ReadAllBytes(path));
            Assert.Equal([path], Directory.GetFiles(root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ZipArchive_Abort()
    {
        var root = Directory.CreateTempSubdirectory("mfc-zip-").FullName;
        var archivePath = Path.Combine(root, "archive.zip");
        var sourcePath = Path.Combine(root, "missing.txt");
        try
        {
            void CreateArchive()
            {
                #region ZipArchive_Abort
                using var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create);
                try
                {
                    archive.CreateEntryFromFile(sourcePath, "file.txt");
                }
                catch
                {
                    // Do not replace the previous archive by an incomplete one
                    archive.Abort();
                    throw;
                }
                #endregion
            }

            Assert.Throws<FileNotFoundException>(CreateArchive);
            Assert.Empty(Directory.GetFiles(root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Update_Stream_NoSpace_KeepsTheArchive(bool partialExtension)
    {
        var data = Write(CreateFiles(), new ZipCompressionOptions(), seekable: true);
        var failure = new IOException("The disk is full.");
        using var stream = new FailingStream(seekable: true, maxLength: long.MaxValue, failure);
        stream.Write(data);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true);
        using (var entry = archive.CreateEntry("new").Open())
        {
            entry.Write(Ppmd7Tests.CreateRandomData(10_000, seed: 2));
        }

        stream.MaxAllocatedLength = partialExtension ? data.Length + 100 : data.Length;
        Assert.Same(failure, Assert.Throws<IOException>(archive.Dispose));
        Assert.Equal(data, stream.ToArray());
    }

    [Fact]
    public void Update_Stream_FailedCopy_KeepsTheNewArchive()
    {
        var files = CreateFiles();
        var failure = new IOException("The device is not ready.");
        using var stream = new FailingStream(seekable: true, maxLength: long.MaxValue, failure);
        stream.Write(Write(files, new ZipCompressionOptions(), seekable: true));
        using var archive = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true);
        archive.GetEntry("random.bin")!.Delete();
        files.Remove("random.bin");
        stream.MaxLength = 100;
        var exception = Assert.Throws<IOException>(archive.Dispose);
        Assert.Same(failure, exception.InnerException);

        var path = exception.Message.Split('\'')[1];
        try
        {
            AssertForwardReader(File.ReadAllBytes(path), files, new ArchiveReaderOptions());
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
    public void Update_AddDeleteReplace()
    {
        var files = CreateFiles();
        using var stream = new MemoryStream();
        stream.Write(Write(files, new ZipCompressionOptions { Password = Password, CompressionMethod = ZipCompressionMethod.Lzma }, seekable: true));
        var original = stream.ToArray();
        var originalEntry = ReadRawEntry(original, "text.txt");

        // The existing entries are copied without the password
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true, readerOptions: null, new ZipCompressionOptions { CompressionMethod = ZipCompressionMethod.BZip2 }))
        {
            archive.GetEntry("random.bin")!.Delete();
            archive.GetEntry("small.txt")!.Delete();
            using (var replaced = archive.CreateEntry("small.txt").Open())
            {
                replaced.Write("replaced"u8);
            }

            archive.CreateEntry("new/");
            archive.CreateSymbolicLinkEntry("new/link", "../text.txt");
            archive.GetEntry("text.txt")!.SetComment("updated comment");
            archive.Comment = "updated archive";
        }

        stream.Position = 0;
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true, new ArchiveReaderOptions { Password = Password }, compressionOptions: null))
        {
            Assert.Equal(["empty.txt", "text.txt", "dir/", "dir/nested.txt", "small.txt", "new/", "new/link"], archive.Entries.Select(entry => entry.FullName));
            Assert.Equal("updated archive", archive.Comment);
            var text = archive.GetEntry("text.txt")!;
            Assert.Equal("updated comment", text.Comment);
            Assert.Equal(ZipEncryption.Aes256, text.EncryptionMethod);
            Assert.Equal(ZipCompressionMethod.Lzma, text.CompressionMethod);
            Assert.Equal(files["text.txt"], ZipTestData.ReadAll(text.Open()));
            var small = archive.GetEntry("small.txt")!;
            Assert.Equal(ZipCompressionMethod.BZip2, small.CompressionMethod);
            Assert.Equal(ZipEncryption.None, small.EncryptionMethod);
            Assert.Equal("replaced"u8.ToArray(), ZipTestData.ReadAll(small.Open()));
            Assert.Equal("../text.txt", archive.GetEntry("new/link")!.LinkTarget);
        }

        // The local header and the encrypted content are copied as they are
        Assert.Equal(originalEntry, ReadRawEntry(stream.ToArray(), "text.txt"));
        AssertForwardReader(stream.ToArray(), new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["text.txt"] = files["text.txt"], ["small.txt"] = "replaced"u8.ToArray() }, new ArchiveReaderOptions { Password = Password });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Update_CopiesDataDescriptors(bool zip64)
    {
        // Entries written to a stream that is not seekable have data descriptors, which the copy writes again
        var files = CreateFiles();
        var options = new ZipCompressionOptions { Password = Password, Encryption = ZipEncryption.ZipCrypto, Zip64 = zip64 ? Zip64Mode.Always : Zip64Mode.Auto };
        using var stream = new MemoryStream();
        stream.Write(Write(files, options, seekable: false));
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true))
        {
            archive.GetEntry("random.bin")!.Delete();
        }

        files.Remove("random.bin");
        var data = stream.ToArray();
        using (var archive = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read, leaveOpen: false, new ArchiveReaderOptions { Password = Password }, compressionOptions: null))
        {
            foreach (var (name, content) in files)
            {
                Assert.Equal(content, ZipTestData.ReadAll(archive.GetEntry(name)!.Open()));
            }
        }

        AssertForwardReader(data, files, new ArchiveReaderOptions { Password = Password });
    }

    [Fact]
    public void GetEntry_AfterEntriesAreAddedAndDeleted()
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var name in new[] { "a.txt", "b.txt", "a.txt", "dir/" })
            {
                archive.CreateEntry(name);
            }

            Assert.Same(archive.Entries[0], archive.GetEntry("a.txt"));
            var added = archive.CreateEntry("c.txt");
            Assert.Same(added, archive.GetEntry("c.txt"));
        }

        using (var archive = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true))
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

        var closed = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        Assert.Equal(["dir/", "c.txt", "b.txt"], closed.Entries.Select(entry => entry.FullName));
        closed.Dispose();
        Assert.Throws<ObjectDisposedException>(() => closed.GetEntry("c.txt"));
    }

    [Fact]
    public void Update_NoChange_LeavesTheStreamUntouched()
    {
        var data = Write(CreateFiles(), new ZipCompressionOptions(), seekable: true);
        using var stream = new WriteCountingStream(data);
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true))
        {
            Assert.Equal(ZipCompressionMethod.Deflate, archive.Entries[1].CompressionMethod);
            Assert.NotEmpty(ZipTestData.ReadAll(archive.GetEntry("text.txt")!.Open()));
        }

        Assert.Equal(0, stream.WriteCount);
        Assert.Equal(data, stream.ToArray());
    }

    [Fact]
    public void Update_EmptyStream_CreatesAnArchive()
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true))
        {
            using var entry = archive.CreateEntry("a.txt").Open();
            entry.Write("a"u8);
        }

        stream.Position = 0;
        using var result = new ZipArchive(stream);
        Assert.Equal("a"u8.ToArray(), ZipTestData.ReadAll(result.GetEntry("a.txt")!.Open()));
    }

    [Fact]
    public void Update_KeepsThePrependedData()
    {
        var stub = Encoding.ASCII.GetBytes("MZ self-extracting stub");
        using var stream = new MemoryStream();
        stream.Write(stub);
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var entry = archive.CreateEntry("a.txt").Open();
            entry.Write("a"u8);
        }

        using (var archive = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true))
        {
            archive.CreateEntry("b/");
        }

        var data = stream.ToArray();
        Assert.Equal(stub, data[..stub.Length]);
        using var result = new ZipArchive(new MemoryStream(data));
        Assert.Equal(["a.txt", "b/"], result.Entries.Select(entry => entry.FullName));
        Assert.Equal("a"u8.ToArray(), ZipTestData.ReadAll(result.GetEntry("a.txt")!.Open()));
    }

    [Fact]
    public void CreateEntryFromFile_AndCreateFromDirectory()
    {
        var root = Directory.CreateTempSubdirectory("mfc-zip-").FullName;
        try
        {
            var source = Path.Combine(root, "source");
            Directory.CreateDirectory(Path.Combine(source, "sub"));
            File.WriteAllText(Path.Combine(source, "a.txt"), "file a");
            File.WriteAllText(Path.Combine(source, "sub", "b.txt"), "file b");
            var time = new DateTime(2023, 3, 4, 5, 6, 8, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(Path.Combine(source, "a.txt"), time);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(Path.Combine(source, "a.txt"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                File.CreateSymbolicLink(Path.Combine(source, "link"), "a.txt");
            }

            var archivePath = Path.Combine(root, "archive.zip");
            ZipFile.CreateFromDirectory(source, archivePath, new ZipCompressionOptions { CompressionMethod = ZipCompressionMethod.Ppmd }, includeBaseDirectory: true);
            using (var archive = ZipFile.OpenRead(archivePath))
            {
                var file = archive.GetEntry("source/a.txt")!;
                Assert.Equal(new DateTimeOffset(time), file.LastWriteTime);
                Assert.Equal("file a"u8.ToArray(), ZipTestData.ReadAll(file.Open()));
                Assert.True(archive.GetEntry("source/sub/")!.IsDirectory);
                if (!OperatingSystem.IsWindows())
                {
                    Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, file.UnixFileMode);
                    Assert.Equal("a.txt", archive.GetEntry("source/link")!.LinkTarget);
                }
            }

            var extracted = Path.Combine(root, "extracted");
            ZipFile.ExtractToDirectory(archivePath, extracted);
            Assert.Equal("file b", File.ReadAllText(Path.Combine(extracted, "source", "sub", "b.txt")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task CreateFromDirectoryAsync_ExtractToDirectoryAsync()
    {
        var root = Directory.CreateTempSubdirectory("mfc-zip-").FullName;
        try
        {
            var source = Path.Combine(root, "source");
            Directory.CreateDirectory(Path.Combine(source, "empty"));
            await File.WriteAllTextAsync(Path.Combine(source, "a.txt"), "file a", TestContext.Current.CancellationToken);
            var archivePath = Path.Combine(root, "archive.zip");
            await ZipFile.CreateFromDirectoryAsync(source, archivePath, new ZipCompressionOptions { Password = Password, Encryption = ZipEncryption.ZipCrypto }, cancellationToken: TestContext.Current.CancellationToken);

            var extracted = Path.Combine(root, "extracted");
            await ZipFile.ExtractToDirectoryAsync(archivePath, extracted, options: new ArchiveReaderOptions { Password = Password }, cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal("file a", await File.ReadAllTextAsync(Path.Combine(extracted, "a.txt"), TestContext.Current.CancellationToken));
            Assert.True(Directory.Exists(Path.Combine(extracted, "empty")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ZipArchive_Create()
    {
        #region ZipArchive_Create
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            // One entry is written at a time; the stream does not need to be seekable
            var entry = archive.CreateEntry("docs/readme.txt", new ZipEntryOptions { CompressionMethod = ZipCompressionMethod.Lzma });
            using var writer = new StreamWriter(entry.Open());
            writer.Write("Hello from zip");
        }

        stream.Position = 0;
        using (var archive = new ZipArchive(stream))
        {
            var entry = archive.GetEntry("docs/readme.txt")!;
            Assert.Equal(ZipCompressionMethod.Lzma, entry.CompressionMethod);
            using var reader = new StreamReader(entry.Open());
            Assert.Equal("Hello from zip", reader.ReadToEnd());
        }
        #endregion
    }

    [Fact]
    public async Task ZipArchive_CreateAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        #region ZipArchive_CreateAsync
        using var stream = new MemoryStream();
        await using (var archive = await ZipArchive.CreateAsync(stream, ZipArchiveMode.Create, leaveOpen: true, cancellationToken: cancellationToken))
        {
            await using var content = await archive.CreateEntry("readme.txt").OpenAsync(cancellationToken);
            await content.WriteAsync("Hello from zip"u8.ToArray(), cancellationToken);
        }

        await using (var archive = await ZipArchive.CreateAsync(stream, cancellationToken: cancellationToken))
        {
            await using var content = await archive.GetEntry("readme.txt")!.OpenAsync(cancellationToken);
            using var reader = new StreamReader(content);
            Assert.Equal("Hello from zip", await reader.ReadToEndAsync(cancellationToken));
        }
        #endregion
    }

    [Fact]
    public void ZipArchive_Password()
    {
        #region ZipArchive_Password
        var options = new ZipCompressionOptions
        {
            CompressionMethod = ZipCompressionMethod.BZip2,
            Password = "secret",
            Encryption = ZipEncryption.Aes256,
        };

        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true, readerOptions: null, options))
        {
            using var writer = new StreamWriter(archive.CreateEntry("secret.txt").Open());
            writer.Write("Encrypted with WinZip AES");
        }

        stream.Position = 0;
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false, new ArchiveReaderOptions { Password = "secret" }, compressionOptions: null))
        {
            var entry = archive.GetEntry("secret.txt")!;
            Assert.Equal(ZipEncryption.Aes256, entry.EncryptionMethod);
            using var reader = new StreamReader(entry.Open());
            Assert.Equal("Encrypted with WinZip AES", reader.ReadToEnd());
        }
        #endregion
    }

    [Fact]
    public void ZipArchive_Update()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                using var writer = new StreamWriter(archive.CreateEntry("old.txt").Open());
                writer.Write("old");
            }

            #region ZipArchive_Update
            // The archive is rewritten when it is disposed: the entries that are kept are copied without being decoded
            using (var archive = ZipFile.Open(path, ZipArchiveMode.Update))
            {
                archive.GetEntry("old.txt")!.Delete();
                using var writer = new StreamWriter(archive.CreateEntry("new.txt").Open());
                writer.Write("new");
            }

            using (var archive = ZipFile.OpenRead(path))
            {
                Assert.Equal("new.txt", Assert.Single(archive.Entries).FullName);
            }
            #endregion
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ZipFile_CreateFromDirectory()
    {
        var sourceDirectory = Directory.CreateTempSubdirectory("mfc-zip-").FullName;
        var archivePath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            File.WriteAllText(Path.Combine(sourceDirectory, "file.txt"), "content");

            #region ZipFile_CreateFromDirectory
            var options = new ZipCompressionOptions
            {
                CompressionMethod = ZipCompressionMethod.Xz,
                CompressionLevel = CompressionLevel.SmallestSize,
            };

            ZipFile.CreateFromDirectory(sourceDirectory, archivePath, options);

            using var archive = ZipFile.OpenRead(archivePath);
            Assert.Equal("file.txt", archive.Entries[0].FullName);
            #endregion
        }
        finally
        {
            Directory.Delete(sourceDirectory, recursive: true);
            File.Delete(archivePath);
        }
    }

    internal static Dictionary<string, byte[]> CreateFiles()
    {
        var text = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Range(0, 2000).Select(i => $"Line {i}: the quick brown fox jumps over the lazy dog {i * 31 % 97}\n")));
        return new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["empty.txt"] = [],
            ["text.txt"] = text,
            ["random.bin"] = Ppmd7Tests.CreateRandomData(20_000, seed: 11),
            ["small.txt"] = "small"u8.ToArray(),
            ["dir/nested.txt"] = text.AsSpan(0, 1000).ToArray(),
        };
    }

    /// <summary>Writes the files and the "dir/" directory (before "dir/nested.txt").</summary>
    internal static byte[] Write(Dictionary<string, byte[]> files, ZipCompressionOptions options, bool seekable)
    {
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(seekable ? output : ZipTestData.CreateNonSeekableWriteStream(output), ZipArchiveMode.Create, leaveOpen: true, readerOptions: null, options))
        {
            foreach (var (name, content) in files)
            {
                if (name is "dir/nested.txt")
                {
                    archive.CreateEntry("dir/");
                }

                using var stream = archive.CreateEntry(name).Open();

                // Writes of several sizes
                var offset = 0;
                var size = 1;
                while (offset < content.Length)
                {
                    var length = Math.Min(size, content.Length - offset);
                    stream.Write(content, offset, length);
                    offset += length;
                    size = (size * 7) + 3;
                }
            }
        }

        return output.ToArray();
    }

    internal static void AssertForwardReader(byte[] data, Dictionary<string, byte[]> files, ArchiveReaderOptions options)
    {
        using var reader = ArchiveReader.Create(ZipTestData.CreateForwardOnlyStream(data, 13), options);
        Assert.Equal(ArchiveFormat.Zip, reader.Format);
        var found = 0;
        while (reader.MoveToNextEntry())
        {
            var entry = reader.Entry!;
            if (entry.IsDirectory || !files.TryGetValue(entry.FullName, out var content))
                continue;

            Assert.Equal(content, ZipTestData.ReadAll(reader.OpenEntryStream()));
            found++;
        }

        Assert.Equal(files.Count, found);
    }

    private static void AssertBclReader(byte[] data, Dictionary<string, byte[]> files, string? password)
    {
#if !NET11_0_OR_GREATER
        if (password is not null)
            return;
#endif

        using var archive = new System.IO.Compression.ZipArchive(new MemoryStream(data), ZipArchiveMode.Read);
        foreach (var (name, content) in files)
        {
            var entry = archive.GetEntry(name)!;
#if NET11_0_OR_GREATER
            using var stream = password is null ? entry.Open() : entry.Open(password);
#else
            using var stream = entry.Open();
#endif
            Assert.Equal(content, ZipTestData.ReadAll(stream));
        }
    }

    /// <summary>Gets the local header and the content of an entry.</summary>
    private static byte[] ReadRawEntry(byte[] data, string name)
    {
        using var archive = new ZipArchive(new MemoryStream(data));
        var info = archive.GetEntry(name)!.Info;
        var offset = (int)info.LocalHeaderOffset;
        var headerLength = 30 + BitConverter.ToUInt16(data, offset + 26) + BitConverter.ToUInt16(data, offset + 28);
        return data.AsSpan(offset, headerLength + (int)info.CompressedSize).ToArray();
    }

    /// <summary>A stream whose write that goes past a number of bytes fails, once: the next ones succeed.</summary>
    private sealed class FailingStream(bool seekable, long maxLength, IOException exception) : Stream
    {
        private readonly MemoryStream _stream = new();
        private long _written;
        private bool _failed;

        /// <summary>Gets or sets the number of bytes written before the failure.</summary>
        public long MaxLength
        {
            get;
            set
            {
                field = value;
                _written = 0;
            }
        }

        = maxLength;

        /// <summary>Gets or sets the length above which the stream cannot be extended. It is extended up to this length.</summary>
        public long MaxAllocatedLength { get; set; } = long.MaxValue;

        public override bool CanRead => seekable;

        public override bool CanSeek => seekable;

        public override bool CanWrite => true;

        public override long Length => seekable ? _stream.Length : throw new NotSupportedException();

        public override long Position
        {
            get => seekable ? _stream.Position : throw new NotSupportedException();
            set => _stream.Position = value;
        }

        public byte[] ToArray() => _stream.ToArray();

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (!_failed && _written + count > MaxLength)
            {
                _failed = true;
                _stream.Write(buffer, offset, (int)(MaxLength - _written));
                throw exception;
            }

            _written += count;
            _stream.Write(buffer, offset, count);
        }

        public override int Read(byte[] buffer, int offset, int count) => _stream.Read(buffer, offset, count);

        public override long Seek(long offset, SeekOrigin origin) => _stream.Seek(offset, origin);

        public override void SetLength(long value)
        {
            if (value > MaxAllocatedLength)
            {
                _stream.SetLength(MaxAllocatedLength);
                throw exception;
            }

            _stream.SetLength(value);
        }

        public override void Flush()
        {
        }
    }

    /// <summary>A write-only stream that is not seekable, over a memory stream.</summary>
    private sealed class WriteCountingStream : MemoryStream
    {
        public WriteCountingStream(byte[] data)
        {
            base.Write(data);
            Position = 0;
            WriteCount = 0;
        }

        public int WriteCount { get; private set; }

        public override void Write(byte[] buffer, int offset, int count)
        {
            WriteCount++;
            base.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            WriteCount++;
            base.Write(buffer);
        }

        public override void SetLength(long value)
        {
            WriteCount++;
            base.SetLength(value);
        }
    }

    [Fact]
    public void Update_CommentThatNeedsUtf8_KeepsTheCodePage437Names()
    {
        using var stream = new MemoryStream();
        using (var file = ZipTestData.OpenRead("cp437-names.zip"))
        {
            file.CopyTo(stream);
        }

        using (var archive = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true))
        {
            foreach (var entry in archive.Entries)
            {
                entry.SetComment("日本");
            }
        }

        stream.Position = 0;
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true))
        {
            Assert.Equal(["résumé/café.txt", "日本語.txt"], archive.Entries.Select(entry => entry.FullName));
            Assert.Equal(["日本", "日本"], archive.Entries.Select(entry => entry.Comment));
        }

        // The local headers have the same names: the forward-only reader and System.IO.Compression read them
        stream.Position = 0;
        using (var reader = ArchiveReader.Create(stream, leaveOpen: true))
        {
            var names = new List<string>();
            while (reader.MoveToNextEntry())
            {
                names.Add(reader.Entry!.FullName);
            }

            Assert.Equal(["résumé/café.txt", "日本語.txt"], names);
        }

        stream.Position = 0;
        using var bcl = new System.IO.Compression.ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        Assert.Equal(["résumé/café.txt", "日本語.txt"], bcl.Entries.Select(entry => entry.FullName));
    }

    [Fact]
    public void Write_BZip2_SeveralThreads_SameArchive()
    {
        var content = new byte[2_000_000];
        for (var i = 0; i < content.Length; i++)
        {
            content[i] = (byte)((i * 31) ^ (i >> 7));
        }

        var expected = WriteArchive(maxDegreeOfParallelism: 1);
        Assert.Equal<byte>(expected, WriteArchive(maxDegreeOfParallelism: 4));

        using var result = new ZipArchive(new MemoryStream(expected), ZipArchiveMode.Read);
        using var copy = new MemoryStream();
        using (var stream = Assert.Single(result.Entries).Open())
        {
            stream.CopyTo(copy);
        }

        Assert.Equal<byte>(content, copy.ToArray());

        byte[] WriteArchive(int maxDegreeOfParallelism)
        {
            var output = new MemoryStream();
            var options = new ZipCompressionOptions { CompressionMethod = ZipCompressionMethod.BZip2, MaxDegreeOfParallelism = maxDegreeOfParallelism };
            using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true, readerOptions: null, options))
            {
                using var stream = archive.CreateEntry("file.bin", new ZipEntryOptions { LastWriteTime = new DateTimeOffset(2024, 1, 2, 3, 4, 6, TimeSpan.Zero) }).Open();
                stream.Write(content);
            }

            return output.ToArray();
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void Write_BZip2_UsesTheThreads(int maxDegreeOfParallelism)
    {
        var options = new ZipCompressionOptions { CompressionMethod = ZipCompressionMethod.BZip2, CompressionLevel = CompressionLevel.Fastest, MaxDegreeOfParallelism = maxDegreeOfParallelism };
        using var archive = new ZipArchive(new MemoryStream(), ZipArchiveMode.Create, leaveOpen: false, readerOptions: null, options);
        using var compressor = Meziantou.Framework.Compression.Internals.Zip.ZipWriter.CreateCompressor(archive.CreateEntry("a").Settings!, new MemoryStream());
        Assert.Equal(OperatingSystem.IsBrowser() ? 1 : maxDegreeOfParallelism, Assert.IsType<BZip2Stream>(compressor).MaxCompressionThreads);
    }

    [Fact]
    public void MaxDegreeOfParallelism_InvalidValue()
    {
        var options = new ZipCompressionOptions();
        Assert.Equal(1, options.MaxDegreeOfParallelism);
        options.MaxDegreeOfParallelism = -1;
        Assert.Throws<ArgumentOutOfRangeException>(() => options.MaxDegreeOfParallelism = 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.MaxDegreeOfParallelism = -2);
    }
}
