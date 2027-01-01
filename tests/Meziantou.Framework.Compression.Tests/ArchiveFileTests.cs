using System.Formats.Tar;
using System.IO.Compression;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using Meziantou.Xunit;

namespace Meziantou.Framework.Compression.Tests;

// The files of TestData/Archive are described in TestData/Archive/README.md
public sealed class ArchiveFileTests
{
    private static readonly string[] SampleFiles = ["hello.txt", "docs/lines.txt", "docs/sub/nested.txt"];

    private static string GetPath(string name) => Path.Combine(AppContext.BaseDirectory, "TestData", name);

    public static TheoryData<string, ArchiveFormat, CompressionFormat> DetectionCases => new()
    {
        { "Archive/sample.tar", ArchiveFormat.Tar, CompressionFormat.None },
        { "Archive/sample.tar.gz", ArchiveFormat.Tar, CompressionFormat.GZip },
        { "Archive/sample.tar.bz2", ArchiveFormat.Tar, CompressionFormat.BZip2 },
        { "Archive/sample.tar.xz", ArchiveFormat.Tar, CompressionFormat.Xz },
        { "Archive/sample.tar.lzma", ArchiveFormat.Tar, CompressionFormat.Lzma },
        { "Archive/sample.tar.lz", ArchiveFormat.Tar, CompressionFormat.LZip },
        { "Archive/sample.tar.Z", ArchiveFormat.Tar, CompressionFormat.UnixCompress },
        { "Archive/sample.tar.zst", ArchiveFormat.Tar, CompressionFormat.Zstandard },
        { "Archive/hello.txt.gz", ArchiveFormat.Unknown, CompressionFormat.GZip },
        { "Archive/empty.tar", ArchiveFormat.Tar, CompressionFormat.None },
        { "Archive/sparse-gnu.tar", ArchiveFormat.Tar, CompressionFormat.None },
        { "Archive/sparse-pax-1.0.tar", ArchiveFormat.Tar, CompressionFormat.None },
        { "Zip/deflate.zip", ArchiveFormat.Zip, CompressionFormat.None },
        { "Zip/sfx.zip", ArchiveFormat.Zip, CompressionFormat.None },
        { "Zip/split-infozip.z01", ArchiveFormat.Zip, CompressionFormat.None },
        { "Zip/split-infozip.zip", ArchiveFormat.Zip, CompressionFormat.None },
        { "SevenZip/lzma2.7z", ArchiveFormat.SevenZip, CompressionFormat.None },
        { "Rar/generated-rar5-compressed.rar", ArchiveFormat.Rar, CompressionFormat.None },
        { "Rar/generated-rar4-stored.rar", ArchiveFormat.Rar, CompressionFormat.None },
        { "Archive/README.md", ArchiveFormat.Unknown, CompressionFormat.None },
    };

    public static TheoryData<string> CompressedTars =>
    [
        "Archive/sample.tar",
        "Archive/sample.tar.gz",
        "Archive/sample.tar.bz2",
        "Archive/sample.tar.xz",
        "Archive/sample.tar.lzma",
        "Archive/sample.tar.lz",
        "Archive/sample.tar.Z",
        "Archive/sample.tar.zst",
    ];

    // Created by GNU tar: the old GNU format, and the versions 0.0, 0.1 and 1.0 of the PAX format
    public static TheoryData<string> SparseTars =>
    [
        "Archive/sparse-gnu.tar",
        "Archive/sparse-pax-0.0.tar",
        "Archive/sparse-pax-0.1.tar",
        "Archive/sparse-pax-1.0.tar",
    ];

    [Theory]
    [MemberData(nameof(DetectionCases))]
    public void DetectFormat(string name, ArchiveFormat format, CompressionFormat compression)
    {
        var info = ArchiveFile.DetectFormat(GetPath(name));
        Assert.Equal(new ArchiveFormatInfo(format, compression), info);
    }

    [Fact]
    public void DetectFormat_RestoresPosition()
    {
        using var stream = File.OpenRead(GetPath("Archive/sample.tar.xz"));
        stream.Position = 0;
        _ = ArchiveFile.DetectFormat(stream);
        Assert.Equal(0, stream.Position);
    }

    [Fact]
    public void DetectFormat_RequiresSeekableStream()
    {
        using var stream = ZipTestData.CreateForwardOnlyStream(File.ReadAllBytes(GetPath("Archive/sample.tar")), 512);
        Assert.Throws<ArgumentException>("stream", () => ArchiveFile.DetectFormat(stream));
    }

    [Theory]
    [InlineData(512, ArchiveFormat.Tar)]
    [InlineData(1024, ArchiveFormat.Tar)]
    [InlineData(100_000, ArchiveFormat.Tar)]
    [InlineData(511, ArchiveFormat.Unknown)]
    [InlineData(0, ArchiveFormat.Unknown)]
    public void DetectFormat_Zeros(int length, ArchiveFormat format)
    {
        var data = new byte[length];
        Assert.Equal(format, ArchiveFile.DetectFormat(new MemoryStream(data)).Format);
        if (format is ArchiveFormat.Tar)
        {
            using var archive = ArchiveFile.Open(new MemoryStream(data));
            Assert.Equal(ArchiveFormat.Tar, archive.Format);
            Assert.Empty(archive.Entries);

            using var reader = ArchiveReader.Create(ZipTestData.CreateForwardOnlyStream(data, 100));
            Assert.Equal(ArchiveFormat.Tar, reader.Format);
            Assert.False(reader.MoveToNextEntry());
        }
    }

    [Fact]
    public void DetectFormat_ZerosThenOtherData()
    {
        // An ISO 9660 image starts with 32 KiB of zeros
        byte[] data = [.. new byte[32 * 1024], 1, .. "CD001"u8, .. new byte[2000]];
        Assert.Equal(new ArchiveFormatInfo(ArchiveFormat.Unknown, CompressionFormat.None), ArchiveFile.DetectFormat(new MemoryStream(data)));
        Assert.Throws<InvalidDataException>(() => ArchiveFile.Open(new MemoryStream(data)));

        var compressed = CompressGZip(data);
        Assert.Equal(new ArchiveFormatInfo(ArchiveFormat.Unknown, CompressionFormat.GZip), ArchiveFile.DetectFormat(new MemoryStream(compressed)));
        Assert.Throws<InvalidDataException>(() => ArchiveFile.Open(new MemoryStream(compressed)));
    }

    [Fact]
    public void EmptyTar_Compressed()
    {
        var compressed = CompressGZip(File.ReadAllBytes(GetPath("Archive/empty.tar")));
        Assert.Equal(new ArchiveFormatInfo(ArchiveFormat.Tar, CompressionFormat.GZip), ArchiveFile.DetectFormat(new MemoryStream(compressed)));
        using var archive = ArchiveFile.Open(new MemoryStream(compressed));
        Assert.Equal(ArchiveFormat.Tar, archive.Format);
        Assert.Empty(archive.Entries);

        using var reader = ArchiveReader.Create(ZipTestData.CreateForwardOnlyStream(compressed, 100));
        Assert.Equal(CompressionFormat.GZip, reader.CompressionFormat);
        Assert.False(reader.MoveToNextEntry());
    }

    [Theory]
    [InlineData(TarEntryFormat.V7)]
    [InlineData(TarEntryFormat.Ustar)]
    [InlineData(TarEntryFormat.Pax)]
    [InlineData(TarEntryFormat.Gnu)]
    public async Task Tar_FirstNameThatLooksLikeACompressionSignature(TarEntryFormat format)
    {
        foreach (var name in new[] { "LZIP-notes.txt", "BZh1", "BZh9.txt" })
        {
            using var tar = new MemoryStream();
            using (var writer = new TarWriter(tar, format, leaveOpen: true))
            {
                TarEntry entry = format switch
                {
                    TarEntryFormat.V7 => new V7TarEntry(TarEntryType.V7RegularFile, name),
                    TarEntryFormat.Ustar => new UstarTarEntry(TarEntryType.RegularFile, name),
                    TarEntryFormat.Gnu => new GnuTarEntry(TarEntryType.RegularFile, name),
                    _ => new PaxTarEntry(TarEntryType.RegularFile, name),
                };
                entry.DataStream = new MemoryStream("content"u8.ToArray());
                writer.WriteEntry(entry);
            }

            var data = tar.ToArray();
            await AssertSingleTarEntry(data, CompressionFormat.None, name);
            await AssertSingleTarEntry(CompressGZip(data), CompressionFormat.GZip, name);
        }
    }

    [Theory]
    [InlineData("BZh9", CompressionFormat.BZip2)]
    [InlineData("LZIP", CompressionFormat.LZip)]
    public void DetectFormat_CompressionSignatureWithTheMagicOfTarOnly(string signature, CompressionFormat compression)
    {
        // Compressed data can contain the magic of ustar at its position, but not with the checksum of a header
        var data = new byte[1024];
        Encoding.ASCII.GetBytes(signature, data);
        "ustar\000"u8.CopyTo(data.AsSpan(257));
        Assert.Equal(new ArchiveFormatInfo(ArchiveFormat.Unknown, compression), ArchiveFile.DetectFormat(new MemoryStream(data)));
    }

    // The frames that do not end in the first bytes that are read to detect the format (1 KiB) are in the last cases
    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(0, 0, 7)]
    [InlineData(1008)]
    [InlineData(1016)]
    [InlineData(2000)]
    [InlineData(100, 200_000, 0)]
    public async Task Zstandard_LeadingSkippableFrames(params int[] lengths)
    {
        var frames = CreateSkippableFrames(lengths);
        byte[] data = [.. frames, .. File.ReadAllBytes(GetPath("Archive/sample.tar.zst"))];
        var expectedFormat = new ArchiveFormatInfo(ArchiveFormat.Tar, CompressionFormat.Zstandard);
        Assert.Equal(expectedFormat, ArchiveFile.DetectFormat(new MemoryStream(data)));
        Assert.Equal(expectedFormat, await ArchiveFile.DetectFormatAsync(new MemoryStream(data), cancellationToken: TestContext.Current.CancellationToken));

        using (var archive = ArchiveFile.Open(new MemoryStream(data)))
        {
            AssertSample(archive.Entries, readTwice: false);
        }

        await using (var archive = await ArchiveFile.OpenAsync(new MemoryStream(data), cancellationToken: TestContext.Current.CancellationToken))
        {
            AssertSample(archive.Entries, readTwice: false);
        }

        foreach (var stream in new Stream[] { new MemoryStream(data), ZipTestData.CreateForwardOnlyStream(data, 333) })
        {
            using var reader = ArchiveReader.Create(stream);
            Assert.Equal(CompressionFormat.Zstandard, reader.CompressionFormat);
            var entries = new List<ArchiveEntry>();
            while (reader.MoveToNextEntry())
            {
                entries.Add(reader.Entry!);
            }

            AssertSampleEntries(entries);
        }

        foreach (var stream in new Stream[] { new MemoryStream(data), ZipTestData.CreateForwardOnlyStream(data, 333) })
        {
            await using var reader = await ArchiveReader.CreateAsync(stream, cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(CompressionFormat.Zstandard, reader.CompressionFormat);
            var entries = new List<ArchiveEntry>();
            while (await reader.MoveToNextEntryAsync(TestContext.Current.CancellationToken))
            {
                entries.Add(reader.Entry!);
            }

            AssertSampleEntries(entries);
        }
    }

    [Fact]
    public void DetectFormat_SkippableFrameBeforeOtherData()
    {
        // LZ4 has the same skippable frames: the frame that follows tells the format, when it is in the first bytes
        byte[] lz4 = [.. CreateSkippableFrames(0, 10), 0x04, 0x22, 0x4D, 0x18, .. new byte[100]];
        Assert.Equal(new ArchiveFormatInfo(ArchiveFormat.Unknown, CompressionFormat.None), ArchiveFile.DetectFormat(new MemoryStream(lz4)));
        Assert.Throws<InvalidDataException>(() => ArchiveFile.Open(new MemoryStream(lz4)));

        // Only skippable frames, or a part of one: valid or truncated Zstandard data, but not an archive
        foreach (var data in new[] { CreateSkippableFrames(10), CreateSkippableFrames(10)[..12], CreateSkippableFrames(10)[..6], CreateSkippableFrames(10, 0)[..20] })
        {
            Assert.Equal(new ArchiveFormatInfo(ArchiveFormat.Unknown, CompressionFormat.Zstandard), ArchiveFile.DetectFormat(new MemoryStream(data)));
            Assert.Throws<InvalidDataException>(() => ArchiveFile.Open(new MemoryStream(data)));
            Assert.Throws<InvalidDataException>(() => ArchiveReader.Create(new MemoryStream(data)));
        }
    }

    /// <summary>Creates Zstandard skippable frames, with each of their 16 magic numbers in turn.</summary>
    private static byte[] CreateSkippableFrames(params int[] lengths)
    {
        using var frames = new MemoryStream();
        for (var i = 0; i < lengths.Length; i++)
        {
            frames.Write([(byte)(0x50 + (i % 16)), 0x2A, 0x4D, 0x18]);
            frames.Write(BitConverter.GetBytes(lengths[i]));
            frames.Write(Enumerable.Repeat((byte)0xA5, lengths[i]).ToArray());
        }

        return frames.ToArray();
    }

    /// <summary>Checks that the methods that detect the format read a tar archive that has one file, whose content is "content".</summary>
    private static async Task AssertSingleTarEntry(byte[] data, CompressionFormat compression, string name)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        Assert.Equal(new ArchiveFormatInfo(ArchiveFormat.Tar, compression), ArchiveFile.DetectFormat(new MemoryStream(data)));
        Assert.Equal(new ArchiveFormatInfo(ArchiveFormat.Tar, compression), await ArchiveFile.DetectFormatAsync(new MemoryStream(data), cancellationToken: cancellationToken));
        using (var archive = ArchiveFile.Open(new MemoryStream(data)))
        {
            var entry = Assert.Single(archive.Entries);
            Assert.Equal(name, entry.FullName);
            Assert.Equal("content"u8.ToArray(), Read(entry));
        }

        using (var reader = ArchiveReader.Create(ZipTestData.CreateForwardOnlyStream(data, 100)))
        {
            Assert.Equal(compression, reader.CompressionFormat);
            Assert.True(reader.MoveToNextEntry());
            Assert.Equal(name, reader.Entry!.FullName);
            Assert.Equal("content"u8.ToArray(), Read(reader.Entry));
            Assert.False(reader.MoveToNextEntry());
        }

        await using var asyncReader = await ArchiveReader.CreateAsync(ZipTestData.CreateForwardOnlyStream(data, 100), cancellationToken: cancellationToken);
        Assert.Equal(compression, asyncReader.CompressionFormat);
        Assert.True(await asyncReader.MoveToNextEntryAsync(cancellationToken));
        Assert.Equal(name, asyncReader.Entry!.FullName);
        Assert.False(await asyncReader.MoveToNextEntryAsync(cancellationToken));
    }

    [Fact]
    public void DetectFormat_UsesTheMemoryLimitOfTheOptions()
    {
        // The frame needs a window of 8 MiB, and its content is 1 GiB of zeros (RLE blocks of 128 KiB), after the tar header
        var data = CreateLargeZstandardTar();
        var options = new ArchiveReaderOptions { MaxMemoryUsage = 1024 * 1024 };
        Assert.Equal(new ArchiveFormatInfo(ArchiveFormat.Tar, CompressionFormat.Zstandard), ArchiveFile.DetectFormat(new MemoryStream(data)));
        Assert.Equal(new ArchiveFormatInfo(ArchiveFormat.Unknown, CompressionFormat.Zstandard), ArchiveFile.DetectFormat(new MemoryStream(data), options));

        var allocated = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<InvalidDataException>(() => ArchiveFile.Open(new MemoryStream(data), options));
        Assert.Throws<InvalidDataException>(() => ArchiveReader.Create(new MemoryStream(data), options));
        Assert.Equal(ArchiveFormat.Tar, ArchiveFile.DetectFormat(new MemoryStream(data), new ArchiveReaderOptions { MaxMemoryUsage = 8 * 1024 * 1024 }).Format);
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - allocated < 4 * 1024 * 1024);
    }

    /// <summary>Creates a .tar.zst with a file of 1 GiB of zeros: the frame has a raw block with the header of the file, then RLE blocks.</summary>
    private static byte[] CreateLargeZstandardTar()
    {
        const int BlockLength = 128 * 1024;
        const long FileLength = 1024 * 1024 * 1024;
        using var tar = new MemoryStream();
        using (var writer = new System.Formats.Tar.TarWriter(tar, System.Formats.Tar.TarEntryFormat.Ustar, leaveOpen: true))
        {
            writer.WriteEntry(new System.Formats.Tar.UstarTarEntry(System.Formats.Tar.TarEntryType.RegularFile, "zeros.bin"));
        }

        var header = tar.ToArray().AsSpan(0, 512).ToArray();
        SetTarSize(header, System.Text.Encoding.ASCII.GetBytes(Convert.ToString(FileLength, 8).PadLeft(11, '0')));

        using var frame = new MemoryStream();
        frame.Write([0x28, 0xB5, 0x2F, 0xFD, 0, (23 - 10) << 3]);
        WriteBlockHeader(length: 512, type: 0, last: false);
        frame.Write(header);
        for (var i = 0; i < FileLength / BlockLength; i++)
        {
            WriteBlockHeader(BlockLength, type: 1, last: false);
            frame.WriteByte(0);
        }

        WriteBlockHeader(1024, type: 1, last: true);
        frame.WriteByte(0);
        return frame.ToArray();

        void WriteBlockHeader(int length, int type, bool last)
        {
            var value = (length << 3) | (type << 1) | (last ? 1 : 0);
            frame.Write([(byte)value, (byte)(value >> 8), (byte)(value >> 16)]);
        }
    }

    [Theory]
    [MemberData(nameof(CompressedTars))]
    public void Open_Tar(string name)
    {
        using var archive = ArchiveFile.Open(GetPath(name));
        Assert.Equal(ArchiveFormat.Tar, archive.Format);
        AssertSample(archive.Entries, readTwice: true);
    }

    [Theory]
    [MemberData(nameof(CompressedTars))]
    public void ArchiveReader_Tar_NonSeekable(string name)
    {
        using var reader = ArchiveReader.Create(ZipTestData.CreateForwardOnlyStream(File.ReadAllBytes(GetPath(name)), 7));
        Assert.Equal(ArchiveFormat.Tar, reader.Format);
        var entries = new List<ArchiveEntry>();
        var contents = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        while (reader.MoveToNextEntry())
        {
            var entry = reader.Entry!;
            entries.Add(entry);
            if (!entry.IsDirectory && entry.LinkTarget is null)
            {
                using var stream = reader.OpenEntryStream();
                contents[entry.FullName] = ReadAll(stream);
            }
        }

        Assert.False(reader.MoveToNextEntry());
        Assert.Null(reader.Entry);
        AssertSampleEntries(entries);
        Assert.HasCount(3, contents);
        Assert.Equal("Hello, archive!\n"u8.ToArray(), contents["hello.txt"]);
    }

    [Fact]
    public async Task ArchiveReader_Tar_Async_SkipsUnreadContent()
    {
        await using var reader = ArchiveReader.Create(ZipTestData.CreateForwardOnlyStream(File.ReadAllBytes(GetPath("Archive/sample.tar.gz")), 100));
        var names = new List<string>();
        while (await reader.MoveToNextEntryAsync(TestContext.Current.CancellationToken))
        {
            names.Add(reader.Entry!.FullName);
        }

        Assert.Equal(["hello.txt", "docs/", "docs/lines.txt", "docs/sub/", "docs/sub/nested.txt", "link-to-hello"], names);
    }

    [Theory]
    [InlineData("Archive/sample.tar")]
    [InlineData("Archive/sample.tar.gz")]
    [InlineData("Archive/sample.tar.bz2")]
    [InlineData("Archive/sample.tar.Z")]
    [InlineData("Archive/sample.tar.xz")]
    [InlineData("Archive/sample.tar.lzma")]
    [InlineData("Archive/sample.tar.lz")]
    [InlineData("Archive/sample.tar.zst")]
    [InlineData("Archive/sparse-gnu.tar")]
    [InlineData("Archive/sparse-pax-0.0.tar")]
    [InlineData("Archive/sparse-pax-1.0.tar")]
    public async Task ArchiveReader_CreateAsync_StreamThatRefusesSynchronousReads(string name)
    {
        var bytes = File.ReadAllBytes(GetPath(name));
        using var archive = ArchiveFile.Open(new MemoryStream(bytes));
        var expected = archive.Entries.Select(entry => (entry.FullName, entry.Length, entry.IsDirectory ? "" : Hash(entry))).ToList();
        foreach (var maxRead in new[] { 1, 100_000 })
        {
            foreach (var readContent in new[] { true, false })
            {
                var actual = new List<(string FullName, long Length, string Hash)>();
                await using var reader = await ArchiveReader.CreateAsync(ZipTestData.CreateAsyncOnlyStream(bytes, maxRead), cancellationToken: TestContext.Current.CancellationToken);
                Assert.Equal(ArchiveFormat.Tar, reader.Format);
                while (await reader.MoveToNextEntryAsync(TestContext.Current.CancellationToken))
                {
                    var entry = reader.Entry!;
                    var hash = "";
                    if (!entry.IsDirectory && readContent)
                    {
                        await using var stream = reader.OpenEntryStream();
                        hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, TestContext.Current.CancellationToken));
                    }

                    actual.Add((entry.FullName, entry.Length, hash));
                }

                Assert.Equal(readContent ? expected : expected.Select(entry => (entry.FullName, entry.Length, "")), actual);
            }
        }
    }

    [Fact]
    public async Task ArchiveReader_CreateAsync_Path()
    {
        await using (var reader = await ArchiveReader.CreateAsync(GetPath("Archive/sample.tar.gz"), cancellationToken: TestContext.Current.CancellationToken))
        {
            Assert.Equal(CompressionFormat.GZip, reader.CompressionFormat);
            Assert.True(await reader.MoveToNextEntryAsync(TestContext.Current.CancellationToken));
            Assert.Equal("hello.txt", reader.Entry!.FullName);
        }

        await Assert.ThrowsAsync<InvalidDataException>(async () => await ArchiveReader.CreateAsync(GetPath("Archive/README.md"), cancellationToken: TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<InvalidDataException>(async () => await ArchiveReader.CreateAsync(GetPath("Archive/hello.txt.gz"), cancellationToken: TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<NotSupportedException>(async () => await ArchiveReader.CreateAsync(GetPath("SevenZip/lzma2.7z"), cancellationToken: TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<FileNotFoundException>(async () => await ArchiveReader.CreateAsync(GetPath("Archive/missing.tar"), cancellationToken: TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("Archive/sample.tar")]
    [InlineData("Archive/sample.tar.gz")]
    [InlineData("Archive/README.md")]
    public async Task ArchiveReader_CreateAsync_LeaveOpen(string name)
    {
        foreach (var leaveOpen in new[] { true, false })
        {
            using var stream = new MemoryStream(File.ReadAllBytes(GetPath(name)));
            try
            {
                await using var reader = await ArchiveReader.CreateAsync(stream, options: null, leaveOpen, TestContext.Current.CancellationToken);
            }
            catch (InvalidDataException)
            {
            }

            Assert.Equal(leaveOpen, stream.CanRead);
        }
    }

    [Fact]
    public async Task ArchiveReader_CanceledMove_CanBeResumed()
    {
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();
        var stream = ZipTestData.CreateAsyncOnlyStream(File.ReadAllBytes(GetPath("Archive/sample.tar")), 100);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await ArchiveReader.CreateAsync(stream, options: null, leaveOpen: true, canceled.Token));

        var names = new List<string>();
        await using var reader = await ArchiveReader.CreateAsync(stream, cancellationToken: TestContext.Current.CancellationToken);
        while (await reader.MoveToNextEntryAsync(TestContext.Current.CancellationToken))
        {
            names.Add(reader.Entry!.FullName);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await reader.MoveToNextEntryAsync(canceled.Token));
        }

        Assert.Equal(["hello.txt", "docs/", "docs/lines.txt", "docs/sub/", "docs/sub/nested.txt", "link-to-hello"], names);
    }

    [Fact]
    public async Task ArchiveReader_CompressedTar_ChecksTheChecksumAfterTheLastEntry()
    {
        // The CRC of the content is in the last 8 bytes of a gzip file. Tar has no checksum for the content of the files
        var data = File.ReadAllBytes(GetPath("Archive/sample.tar.gz"));
        data[^8] ^= 1;
        Assert.Throws<InvalidDataException>(() => ArchiveFile.Open(new MemoryStream(data)));

        using var reader = ArchiveReader.Create(ZipTestData.CreateForwardOnlyStream(data, 0));
        for (var i = 0; i < 6; i++)
        {
            Assert.True(reader.MoveToNextEntry());
        }

        Assert.Throws<InvalidDataException>(() => reader.MoveToNextEntry());

        await using var asyncReader = ArchiveReader.Create(ZipTestData.CreateForwardOnlyStream(data, 0));
        for (var i = 0; i < 6; i++)
        {
            Assert.True(await asyncReader.MoveToNextEntryAsync(TestContext.Current.CancellationToken));
        }

        await Assert.ThrowsAsync<InvalidDataException>(async () => await asyncReader.MoveToNextEntryAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task CompressedTar_GZip_EveryCutThrows()
    {
        // Without a check of the end of the gzip data, a cut where the decompressed data end between two entries hides the next
        // ones, and a cut of the last 20 bytes is not reported
        var data = CompressGZip(CreateSmallTar());
        Assert.Equal(["file0", "file1", "file2", "file3"], await ReadEntryNamesAsync(data));
        for (var length = 0; length < data.Length; length++)
        {
            var truncated = data[..length];
            Assert.Throws<InvalidDataException>(() => ReadEntryNames(truncated));
            Assert.Throws<InvalidDataException>(() => ArchiveFile.Open(new MemoryStream(truncated)));
            await Assert.ThrowsAsync<InvalidDataException>(() => ReadEntryNamesAsync(truncated));
            await Assert.ThrowsAsync<InvalidDataException>(() => ArchiveFile.OpenAsync(new ZipTestData.AsyncOnlyStream(new MemoryStream(truncated), seekable: true), cancellationToken: TestContext.Current.CancellationToken));
        }

        static List<string> ReadEntryNames(byte[] data)
        {
            using var reader = ArchiveReader.Create(ZipTestData.CreateForwardOnlyStream(data, 100));
            var names = new List<string>();
            while (reader.MoveToNextEntry())
            {
                names.Add(reader.Entry!.FullName);
            }

            return names;
        }

        static async Task<List<string>> ReadEntryNamesAsync(byte[] data)
        {
            await using var reader = await ArchiveReader.CreateAsync(ZipTestData.CreateAsyncOnlyStream(data, 100), cancellationToken: TestContext.Current.CancellationToken);
            var names = new List<string>();
            while (await reader.MoveToNextEntryAsync(TestContext.Current.CancellationToken))
            {
                names.Add(reader.Entry!.FullName);
            }

            return names;
        }
    }

    [Fact]
    public void Tar_CutBetweenEntries_IsAccepted()
    {
        // As with tar, the blocks of zeros at the end of an archive are optional. An entry has a header and 1,024 bytes
        const int EntryLength = 512 + 1024;
        var data = CreateSmallTar()[..(2 * EntryLength)];
        using var archive = ArchiveFile.Open(new MemoryStream(data));
        Assert.Equal(["file0", "file1"], archive.Entries.Select(entry => entry.FullName));
        Assert.Throws<InvalidDataException>(() => ArchiveFile.Open(new MemoryStream(data[..^1])));
    }

    [Fact]
    public void CompressedTar_GZip_ConcatenatedMembersAndPadding()
    {
        // As pigz and bgzip write: the members are split anywhere in the archive
        var tar = CreateSmallTar();
        byte[] data = [.. CompressGZip(tar[..700]), .. GZipDecoderStreamTests.EmptyMember, .. CompressGZip(tar[700..]), .. new byte[1000]];
        using var archive = ArchiveFile.Open(new MemoryStream(data));
        Assert.Equal(["file0", "file1", "file2", "file3"], archive.Entries.Select(entry => entry.FullName));

        using var reader = ArchiveReader.Create(ZipTestData.CreateForwardOnlyStream(data, 100));
        foreach (var expected in archive.Entries)
        {
            Assert.True(reader.MoveToNextEntry());
            using var content = reader.OpenEntryStream();
            Assert.Equal(Read(expected), ReadAll(content));
        }

        Assert.False(reader.MoveToNextEntry());
    }

    private static byte[] CreateSmallTar()
    {
        using var output = new MemoryStream();
        using (var writer = new TarWriter(output, TarEntryFormat.Ustar, leaveOpen: true))
        {
            var random = new BZip2StreamTests.PseudoRandom(1);
            for (var i = 0; i < 4; i++)
            {
                var content = new byte[1024];
                random.NextBytes(content);
                writer.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, "file" + i.ToString(CultureInfo.InvariantCulture)) { DataStream = new MemoryStream(content) });
            }
        }

        return output.ToArray();
    }

    [Fact]
    public void ArchiveReader_StreamOfPreviousEntryIsInvalid()
    {
        using var reader = ArchiveReader.Create(GetPath("Archive/sample.tar"));
        Assert.True(reader.MoveToNextEntry());
        var first = reader.Entry!;
        Assert.True(reader.MoveToNextEntry());
        Assert.Throws<InvalidOperationException>(() => first.Open());
    }

    [Fact]
    public void ArchiveReader_OpenEntryStream_BeforeFirstEntry()
    {
        using var reader = ArchiveReader.Create(GetPath("Archive/sample.tar"));
        Assert.Throws<InvalidOperationException>(() => reader.OpenEntryStream());
    }

    [Theory]
    [InlineData("Zip/deflate.zip", ArchiveFormat.Zip)]
    [InlineData("Rar/generated-rar5-compressed.rar", ArchiveFormat.Rar)]
    [InlineData("Rar/generated-rar4-stored.rar", ArchiveFormat.Rar)]
    public void ArchiveReader_AgreesWithArchiveFile(string name, ArchiveFormat format)
    {
        var bytes = File.ReadAllBytes(GetPath(name));
        using var archive = ArchiveFile.Open(new MemoryStream(bytes, writable: false));
        Assert.Equal(format, archive.Format);
        var expected = archive.Entries.Select(entry => (entry.FullName, entry.IsDirectory ? "" : Hash(entry))).ToList();

        using var reader = ArchiveReader.Create(ZipTestData.CreateForwardOnlyStream(bytes, 333));
        Assert.Equal(format, reader.Format);
        var actual = new List<(string, string)>();
        while (reader.MoveToNextEntry())
        {
            actual.Add((reader.Entry!.FullName, reader.Entry.IsDirectory ? "" : Hash(reader.Entry)));
        }

        Assert.Equal(expected, actual);
    }

    [Theory]
    [MemberData(nameof(CompressedTars))]
    [InlineData("Zip/deflate.zip")]
    [InlineData("Zip/descriptor-python.zip")]
    [InlineData("Zip/streamed-infozip.zip")]
    [InlineData("Rar/generated-rar5-compressed.rar")]
    [InlineData("Rar/generated-rar4-stored.rar")]
    public async Task ArchiveReader_NonSeekableStream_Async(string name)
    {
        var bytes = File.ReadAllBytes(GetPath(name));
        using var archive = ArchiveFile.Open(new MemoryStream(bytes, writable: false));
        var expected = archive.Entries.Select(entry => (entry.FullName, entry.IsDirectory ? "" : Hash(entry))).ToList();

        // Every read returns one byte, as a slow network stream may
        await using var reader = ArchiveReader.Create(ZipTestData.CreateForwardOnlyStream(bytes, 1));
        var actual = new List<(string, string)>();
        while (await reader.MoveToNextEntryAsync(TestContext.Current.CancellationToken))
        {
            var entry = reader.Entry!;
            var hash = "";
            if (!entry.IsDirectory)
            {
                var stream = await entry.OpenAsync(TestContext.Current.CancellationToken);
                await using (stream)
                {
                    using var content = new MemoryStream();
                    await stream.CopyToAsync(content, TestContext.Current.CancellationToken);
                    hash = Convert.ToHexString(SHA256.HashData(content.ToArray()));
                }
            }

            actual.Add((entry.FullName, hash));
        }

        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("Archive/sample.tar")]
    [InlineData("Archive/sample.tar.xz")]
    [InlineData("Zip/deflate.zip")]
    [InlineData("SevenZip/lzma2.7z")]
    [InlineData("Rar/generated-rar5-compressed.rar")]
    public void Open_NonSeekableStream_Throws(string name)
    {
        // Random access needs a seekable stream: ArchiveReader reads the stream forward only
        using var stream = ZipTestData.CreateForwardOnlyStream(File.ReadAllBytes(GetPath(name)), 1000);
        Assert.Throws<ArgumentException>("stream", () => ArchiveFile.Open(stream, leaveOpen: true));
    }

    [Fact]
    public void ArchiveReader_SevenZip_NotSupported()
    {
        using var stream = File.OpenRead(GetPath("SevenZip/lzma2.7z"));
        Assert.Throws<NotSupportedException>(() => ArchiveReader.Create(stream, leaveOpen: true));
    }

    [Fact]
    public void ArchiveReader_SeekableStream_LeaveOpen()
    {
        using var stream = File.OpenRead(GetPath("Zip/deflate.zip"));
        using (var reader = ArchiveReader.Create(stream, leaveOpen: true))
        {
            Assert.True(reader.MoveToNextEntry());
        }

        Assert.True(stream.CanRead);
    }

    [Fact]
    public void Open_SevenZipAndRarAndZip()
    {
        using var sevenZip = ArchiveFile.Open(GetPath("SevenZip/lzma2.7z"));
        Assert.IsType<SevenZipArchive>(sevenZip);
        using var rar = ArchiveFile.Open(GetPath("Rar/generated-rar5-compressed.rar"));
        Assert.IsType<RarArchive>(rar);
        using var zip = ArchiveFile.Open(GetPath("Zip/deflate.zip"));
        Assert.IsType<ZipArchive>(zip);
    }

    [Theory]
    [InlineData("Archive")]
    [InlineData("Rar")]
    [InlineData("SevenZip")]
    [InlineData("Zip")]
    public async Task OpenAsync_AgreesWithOpen(string directory)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var options = new ArchiveReaderOptions { Password = "password" };
        var opened = 0;
        foreach (var path in Directory.GetFiles(GetPath(directory)))
        {
            var data = await File.ReadAllBytesAsync(path, cancellationToken);
            foreach (var chunkSize in new[] { int.MaxValue, 1000 })
            {
                using var expectedStream = new MemoryStream(data);
                await using var stream = new ScriptedReadStream(data) { Seekable = true, AsyncOnly = true, ChunkSize = chunkSize };
                Assert.Equal(Capture(() => ArchiveFile.DetectFormat(expectedStream, options), out var exception), await CaptureAsync(() => ArchiveFile.DetectFormatAsync(stream, options, cancellationToken), exception));
                Assert.Equal(expectedStream.Position, stream.Position);

                using var expected = Capture(() => ArchiveFile.Open(expectedStream, options, leaveOpen: true), out exception);
                await using var archive = await CaptureAsync(() => ArchiveFile.OpenAsync(stream, options, leaveOpen: true, cancellationToken), exception);
                AssertSameEntries(expected, archive);
                opened += archive is null ? 0 : 1;
            }

            using var expectedFile = Capture(() => ArchiveFile.Open(path, options), out var fileException);
            await using var file = await CaptureAsync(() => ArchiveFile.OpenAsync(path, options, cancellationToken), fileException);
            AssertSameEntries(expectedFile, file);
            Assert.Equal(ArchiveFile.DetectFormat(path, options), await ArchiveFile.DetectFormatAsync(path, options, cancellationToken));
        }

        Assert.True(opened > 0);

        static void AssertSameEntries(Archive? expected, Archive? actual)
        {
            Assert.Equal(expected?.GetType(), actual?.GetType());
            Assert.Equal(expected?.Entries.Select(entry => (entry.FullName, entry.Length)), actual?.Entries.Select(entry => (entry.FullName, entry.Length)));
        }

        static T? Capture<T>(Func<T> func, out Exception? exception)
        {
            try
            {
                exception = null;
                return func();
            }
            catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
            {
                exception = ex;
                return default;
            }
        }

        static async Task<T?> CaptureAsync<T>(Func<Task<T>> func, Exception? expected)
        {
            if (expected is null)
                return await func();

            var exception = await Assert.ThrowsAnyAsync<Exception>(async () => await func());
            Assert.Equal((expected.GetType(), expected.Message), (exception.GetType(), exception.Message));
            return default;
        }
    }

    [Fact]
    public async Task OpenAsync_LeaveOpen()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        foreach (var name in new[] { "Archive/sample.tar", "Archive/sample.tar.gz", "SevenZip/lzma2.7z", "Rar/generated-rar4-stored.rar", "Zip/deflate.zip", "Archive/README.md" })
        {
            foreach (var leaveOpen in new[] { false, true })
            {
                var stream = new MemoryStream(await File.ReadAllBytesAsync(GetPath(name), cancellationToken));
                try
                {
                    await using var archive = await ArchiveFile.OpenAsync(stream, leaveOpen: leaveOpen, cancellationToken: cancellationToken);
                }
                catch (InvalidDataException) when (name is "Archive/README.md")
                {
                }

                Assert.Equal(leaveOpen, stream.CanRead);
            }
        }
    }

    [Fact]
    public void Open_MultiVolumeFromPath()
    {
        using var archive = ArchiveFile.Open(GetPath("SevenZip/volumes.7z.001"));
        Assert.Equal(ArchiveFormat.SevenZip, archive.Format);
        Assert.NotEmpty(archive.Entries);
    }

    [Fact]
    public void Open_SplitZipFromItsLastVolume()
    {
        // The .zip file is the last volume: it starts in the middle of the data of an entry
        using var expected = ZipFile.OpenRead(GetPath("Zip/split-infozip.zip"));
        foreach (var name in new[] { "Zip/split-infozip.zip", "Zip/split-infozip.z01" })
        {
            using var archive = ArchiveFile.Open(GetPath(name));
            Assert.Equal(ArchiveFormat.Zip, archive.Format);
            Assert.Equal(((Archive)expected).Entries.Select(entry => (entry.FullName, entry.Length)), archive.Entries.Select(entry => (entry.FullName, entry.Length)));
            Assert.All(archive.Entries.Where(entry => !entry.IsDirectory), entry => Assert.Equal(entry.Length, Read(entry).Length));
        }
    }

    [Fact]
    public void Open_CompressedFileThatIsNotATar()
    {
        var exception = Assert.Throws<InvalidDataException>(() => ArchiveFile.Open(GetPath("Archive/hello.txt.gz")));
        Assert.Contains("GZip", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Open_UnknownData()
    {
        Assert.Throws<InvalidDataException>(() => ArchiveFile.Open(GetPath("Archive/README.md")));
        Assert.Throws<InvalidDataException>(() => ArchiveReader.Create(GetPath("Archive/README.md")));
    }

    [Fact]
    public void EmptyZip64Archive()
    {
        // The archive is its zip64 end of central directory records
        using var zip = new MemoryStream();
        using (new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true, readerOptions: null, new ZipCompressionOptions { Zip64 = Zip64Mode.Always }))
        {
        }

        Assert.Equal(ArchiveFormat.Zip, ArchiveFile.DetectFormat(new MemoryStream(zip.ToArray())).Format);
        using var reader = ArchiveReader.Create(new MemoryStream(zip.ToArray()));
        Assert.Equal(ArchiveFormat.Zip, reader.Format);
        Assert.False(reader.MoveToNextEntry());
    }

    [Theory]
    [MemberData(nameof(SparseTars))]
    public void Tar_SparseFiles(string name)
    {
        // The contents are described in TestData/Archive/README.md
        (string Name, long Length, string Hash)[] expected =
        [
            ("sparse.bin", 200_000, "33F5499F640589AD1D85A90EE919CBD54BABFDF95163F12CD8FAEBA923E76FA8"),
            ("hole.bin", 65_536, "DE2F256064A0AF797747C2B97505DC0B9F3DF0DE4F489EAC731C23AE9CA9CC31"),
            ("many.bin", 100_000, "78F71EE9FF8DAB83C2C210E156F04B9B2BD142C253FD733F3AE8D5CFA276BA93"),
            ("after.txt", 23, "A2B27702F39C501EFFCC5ED9C28B4D863DEF08DDC695905491D1257ED7574791"),
        ];
        var lastWriteTime = new DateTimeOffset(2024, 1, 2, 3, 4, 5, TimeSpan.Zero);

        using (var archive = ArchiveFile.Open(GetPath(name)))
        {
            Assert.Equal(expected, archive.Entries.Select(entry => (entry.FullName, entry.Length, Hash(entry))));
            Assert.Equal(1024, archive.Entries[0].CompressedLength);
            Assert.Equal(0, archive.Entries[1].CompressedLength);
            Assert.All(archive.Entries, entry => Assert.Equal(lastWriteTime, entry.LastWriteTime));
        }

        var bytes = File.ReadAllBytes(GetPath(name));
        using var reader = ArchiveReader.Create(ZipTestData.CreateForwardOnlyStream(bytes, 1000));
        foreach (var entry in expected)
        {
            Assert.True(reader.MoveToNextEntry());
            Assert.Equal(entry, (reader.Entry!.FullName, reader.Entry.Length, Hash(reader.Entry)));
        }

        Assert.False(reader.MoveToNextEntry());

        // The content that is not read is skipped
        using var skippingReader = ArchiveReader.Create(ZipTestData.CreateForwardOnlyStream(bytes, 1000));
        var names = new List<string>();
        while (skippingReader.MoveToNextEntry())
        {
            names.Add(skippingReader.Entry!.FullName);
        }

        Assert.Equal(expected.Select(entry => entry.Name), names);
    }

    [Fact]
    public void Tar_SparseFile_InvalidMap_Throws()
    {
        // The offset and the length of the first segment of the old GNU format, and the length of the file
        foreach (var (position, value) in new[] { (386, "00000777777\0"), (398, "77777777777\0"), (398, "00000100000\0"), (483, "00000000010\0"), (483, "\u00FF\u00FF\u00FF\u00FF\u00FF\u00FF\u00FF\u00FF\u00FF\u00FF\u00FF\u00FF"), (386, "0000000000x\0") })
        {
            var data = File.ReadAllBytes(GetPath("Archive/sparse-gnu.tar"));
            System.Text.Encoding.Latin1.GetBytes(value).CopyTo(data, position);
            UpdateTarChecksum(data);
            Assert.Throws<InvalidDataException>(() => ArchiveFile.Open(new MemoryStream(data)));
            using var reader = ArchiveReader.Create(new MemoryStream(data));
            Assert.Throws<InvalidDataException>(() => reader.MoveToNextEntry());

            // The reader does not read the rest of the archive as if it were valid
            Assert.Throws<InvalidDataException>(() => reader.MoveToNextEntry());
        }

        // The map at the start of the content, in the version 1.0 of the PAX format: "3\n65536\n..."
        foreach (var value in new[] { "x\n65536\n", "9999999", "99999999999999999999999\n", "\n" })
        {
            var data = File.ReadAllBytes(GetPath("Archive/sparse-pax-1.0.tar"));
            System.Text.Encoding.ASCII.GetBytes(value).CopyTo(data, data.AsSpan().IndexOf("\n65536\n"u8) - 1);
            Assert.Throws<InvalidDataException>(() => ArchiveFile.Open(new MemoryStream(data)));
        }
    }

    [Fact]
    public void Tar_SparseFile_MapLargerThanTheMemoryLimit_Throws()
    {
        Assert.Throws<InvalidDataException>(() => ArchiveFile.Open(GetPath("Archive/sparse-gnu.tar"), new ArchiveReaderOptions { MaxMemoryUsage = 100 }));
        using var archive = ArchiveFile.Open(GetPath("Archive/sparse-gnu.tar"), new ArchiveReaderOptions { MaxMemoryUsage = 2048 });
        Assert.HasCount(4, archive.Entries);
    }

    [Theory]
    [InlineData("GNU.sparse.offset=0", "GNU.sparse.numbytes=0", "GNU.sparse.offset=0", "GNU.sparse.numbytes=0")]
    [InlineData("GNU.sparse.map=0,0,0,0")]
    public void Tar_SparseFile_MapOfTheExtendedAttributesLargerThanTheMemoryLimit_Throws(params string[] attributes)
    {
        var content = new StringBuilder();
        foreach (var attribute in attributes.Prepend("GNU.sparse.size=0"))
        {
            // The length of the record includes its two digits
            content.Append(CultureInfo.InvariantCulture, $"{attribute.Length + 4} {attribute}\n");
        }

        // The extended attributes, then an empty file
        var data = new byte[5 * 512];
        WriteHeader(0, (byte)'x', content.Length);
        Encoding.ASCII.GetBytes(content.ToString()).CopyTo(data, 512);
        WriteHeader(1024, (byte)'0', 0);

        // The map has two segments of 16 bytes
        var options = new ArchiveReaderOptions { MaxMemoryUsage = 31 };
        Assert.Throws<InvalidDataException>(() => ArchiveFile.Open(new MemoryStream(data), options));
        using (var reader = ArchiveReader.Create(new MemoryStream(data), options))
        {
            Assert.Throws<InvalidDataException>(() => reader.MoveToNextEntry());
        }

        using var archive = ArchiveFile.Open(new MemoryStream(data), new ArchiveReaderOptions { MaxMemoryUsage = 32 });
        Assert.Equal(0L, Assert.Single(archive.Entries).Length);

        void WriteHeader(int position, byte type, int length)
        {
            var header = data.AsSpan(position, 512);
            "file"u8.CopyTo(header);
            Encoding.ASCII.GetBytes("0000644\0" + "0000000\0" + "0000000\0" + Convert.ToString(length, 8).PadLeft(11, '0') + "\0" + "00000000000\0" + "        ").CopyTo(header[100..]);
            header[156] = type;
            "ustar\000"u8.CopyTo(header[257..]);
            var checksum = 0;
            foreach (var value in header)
            {
                checksum += value;
            }

            Encoding.ASCII.GetBytes(Convert.ToString(checksum, 8).PadLeft(6, '0') + "\0 ").CopyTo(header[148..]);
        }
    }

    [Theory]
    [InlineData(System.Formats.Tar.TarEntryFormat.V7)]
    [InlineData(System.Formats.Tar.TarEntryFormat.Ustar)]
    [InlineData(System.Formats.Tar.TarEntryFormat.Pax)]
    [InlineData(System.Formats.Tar.TarEntryFormat.Gnu)]
    public void Tar_ReadsTheEntriesOfTarWriter(System.Formats.Tar.TarEntryFormat format)
    {
        var time = new DateTimeOffset(2024, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var isV7 = format is System.Formats.Tar.TarEntryFormat.V7;
        var fileType = isV7 ? System.Formats.Tar.TarEntryType.V7RegularFile : System.Formats.Tar.TarEntryType.RegularFile;

        // The name needs the prefix field of ustar, and it is longer than all the fields in PAX and GNU
        var directoryName = format switch
        {
            System.Formats.Tar.TarEntryFormat.V7 => "dir",
            System.Formats.Tar.TarEntryFormat.Ustar => new string('d', 90),
            _ => new string('d', 300),
        };
        var fileName = directoryName + "/" + new string('f', isV7 ? 50 : 80) + (format is System.Formats.Tar.TarEntryFormat.Pax or System.Formats.Tar.TarEntryFormat.Gnu ? "-\u00E9.txt" : ".txt");

        // Ustar has no field for a link target longer than 100 characters
        var target = format is System.Formats.Tar.TarEntryFormat.Ustar ? directoryName : fileName;

        using var tar = new MemoryStream();
        using (var writer = new System.Formats.Tar.TarWriter(tar, format, leaveOpen: true))
        {
            Write(System.Formats.Tar.TarEntryType.Directory, directoryName + "/");
            Write(fileType, fileName, content: "content"u8.ToArray());
            Write(System.Formats.Tar.TarEntryType.SymbolicLink, "symlink", linkName: target);
            Write(System.Formats.Tar.TarEntryType.HardLink, "hardlink", linkName: target);
            if (!isV7)
            {
                // Skipped: the library returns the files, the directories and the links
                Write(System.Formats.Tar.TarEntryType.Fifo, "fifo");
            }

            Write(fileType, "last.bin", content: new byte[512]);

            void Write(System.Formats.Tar.TarEntryType type, string name, string? linkName = null, byte[]? content = null)
            {
                System.Formats.Tar.TarEntry entry = format switch
                {
                    System.Formats.Tar.TarEntryFormat.V7 => new System.Formats.Tar.V7TarEntry(type, name),
                    System.Formats.Tar.TarEntryFormat.Ustar => new System.Formats.Tar.UstarTarEntry(type, name),
                    System.Formats.Tar.TarEntryFormat.Gnu => new System.Formats.Tar.GnuTarEntry(type, name) { AccessTime = time.AddDays(1) },
                    _ => new System.Formats.Tar.PaxTarEntry(type, name, new Dictionary<string, string>(StringComparer.Ordinal) { ["atime"] = "1704251045.5" }),
                };
                entry.ModificationTime = time;
                entry.Mode = UnixFileMode.UserRead | UnixFileMode.UserExecute;
                if (linkName is not null)
                {
                    entry.LinkName = linkName;
                }

                if (content is not null)
                {
                    entry.DataStream = new MemoryStream(content);
                }

                writer.WriteEntry(entry);
            }
        }

        using var archive = ArchiveFile.Open(new MemoryStream(tar.ToArray()));
        Assert.Equal([directoryName + "/", fileName, "symlink", "hardlink", "last.bin"], archive.Entries.Select(entry => entry.FullName));
        Assert.True(archive.Entries[0].IsDirectory);
        Assert.Equal("content"u8.ToArray(), Read(archive.Entries[1]));
        Assert.Equal(target, archive.Entries[2].LinkTarget);
        Assert.Equal(target, archive.Entries[3].HardLinkTarget);
        Assert.Equal(512, archive.Entries[4].Length);
        Assert.All(archive.Entries, entry => Assert.Equal(time, entry.LastWriteTime));
        Assert.All(archive.Entries, entry => Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserExecute, entry.UnixFileMode));
        Assert.Equal(format switch
        {
            System.Formats.Tar.TarEntryFormat.Pax => time.AddDays(1).AddSeconds(0.5),
            System.Formats.Tar.TarEntryFormat.Gnu => time.AddDays(1),
            _ => null,
        }, archive.Entries[1].LastAccessTime);
    }

    [Fact]
    public void Tar_EndOfTheArchive()
    {
        using var tar = new MemoryStream();
        using (var writer = new System.Formats.Tar.TarWriter(tar, System.Formats.Tar.TarEntryFormat.Ustar, leaveOpen: true))
        {
            writer.WriteEntry(new System.Formats.Tar.UstarTarEntry(System.Formats.Tar.TarEntryType.RegularFile, "a.txt") { DataStream = new MemoryStream("content"u8.ToArray()) });
        }

        // Like GNU tar, the library accepts an archive that ends after an entry, even without the padding of its content
        var data = tar.ToArray();
        foreach (var length in new[] { 512 + 7, 1024, 1536, 2048 })
        {
            using var archive = ArchiveFile.Open(new MemoryStream(data[..length]));
            Assert.Equal("content"u8.ToArray(), Read(Assert.Single(archive.Entries)));

            using var reader = ArchiveReader.Create(ZipTestData.CreateForwardOnlyStream(data[..length], 100));
            Assert.True(reader.MoveToNextEntry());
            Assert.False(reader.MoveToNextEntry());
        }

        // A part of the content, or of the next header
        foreach (var length in new[] { 512 + 6, 1025 })
        {
            Assert.Throws<InvalidDataException>(() => ArchiveFile.Open(new MemoryStream(data[..length])));

            using var reader = ArchiveReader.Create(ZipTestData.CreateForwardOnlyStream(data[..length], 100));
            Assert.True(reader.MoveToNextEntry());
            Assert.Throws<InvalidDataException>(() => reader.MoveToNextEntry());
        }
    }

    [Fact]
    public void Tar_PrefixAfterExtendedAttributesWithoutPath()
    {
        // The extended attributes only replace the fields they contain, as for tar
        var attributes = "20 atime=1704182645\n"u8.ToArray();
        var data = new List<byte>();
        Add("PaxHeader/file.txt", prefix: "", type: 'x', attributes);
        Add("file.txt", prefix: "dir/sub", type: '0', "content"u8.ToArray());
        data.AddRange(new byte[1024]);

        using var archive = ArchiveFile.Open(new MemoryStream([.. data]));
        var entry = Assert.Single(archive.Entries);
        Assert.Equal("dir/sub/file.txt", entry.FullName);
        Assert.Equal(7, entry.Length);

        void Add(string name, string prefix, char type, byte[] content)
        {
            var header = new byte[512];
            Encoding.ASCII.GetBytes(name, header);
            Encoding.ASCII.GetBytes(Convert.ToString(content.Length, 8).PadLeft(11, '0'), header.AsSpan(124));
            header[156] = (byte)type;
            "ustar\000"u8.CopyTo(header.AsSpan(257));
            Encoding.ASCII.GetBytes(prefix, header.AsSpan(345));
            UpdateTarChecksum(header);
            data.AddRange(header);
            data.AddRange(content);
            data.AddRange(new byte[512 - content.Length]);
        }
    }

    [Fact]
    public void Tar_WrongHeaderChecksum_Throws()
    {
        var data = File.ReadAllBytes(GetPath("Archive/sparse-gnu.tar"));
        data[0] ^= 1;
        Assert.Throws<InvalidDataException>(() => ArchiveFile.Open(new MemoryStream(data)));
    }

    [Fact]
    public void Tar_TruncatedContent_Throws()
    {
        using var tar = new MemoryStream();
        using (var writer = new System.Formats.Tar.TarWriter(tar, leaveOpen: true))
        {
            writer.WriteEntry(new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.RegularFile, "data.bin") { DataStream = new MemoryStream(new byte[2000]) });
        }

        // The archive ends in the middle of the content of the entry
        var data = tar.ToArray();
        var truncated = data.AsSpan(0, data.Length - 1024 - 1024).ToArray();

        Assert.Throws<InvalidDataException>(() => ArchiveFile.Open(new MemoryStream(truncated)));

        using var reader = ArchiveReader.Create(new MemoryStream(truncated));
        Assert.True(reader.MoveToNextEntry());
        using var content = reader.OpenEntryStream();
        Assert.Throws<InvalidDataException>(() => content.CopyTo(Stream.Null));
    }

    [Fact]
    public void Tar_ExtendedAttributesLargerThanAllowed_Throws()
    {
        using var tar = new MemoryStream();
        using (var writer = new System.Formats.Tar.TarWriter(tar, leaveOpen: true))
        {
            writer.WriteEntry(new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.RegularFile, "a.txt", new Dictionary<string, string>(StringComparer.Ordinal) { ["comment"] = "x" }) { DataStream = new MemoryStream("A"u8.ToArray()) });
        }

        // The size field of the extended attributes header is the largest value it can hold, and its checksum is updated
        var data = tar.ToArray();
        SetTarSize(data, "77777777777\0"u8);

        Assert.Throws<InvalidDataException>(() => ArchiveFile.Open(new MemoryStream(data)));
        using var reader = ArchiveReader.Create(new MemoryStream(data));
        Assert.Throws<InvalidDataException>(() => reader.MoveToNextEntry());
    }

    [Theory]
    [InlineData("14000000000\0")]
    [InlineData("\u0080\0\0\0\0\0\0\0`\0\0\0")]
    public async Task Tar_ExtendedAttributesLargerThanAllowed_ThrowWithoutAllocatingTheirSize(string size)
    {
        using var tar = new MemoryStream();
        using (var writer = new System.Formats.Tar.TarWriter(tar, leaveOpen: true))
        {
            writer.WriteEntry(new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.RegularFile, "a.txt", new Dictionary<string, string>(StringComparer.Ordinal) { ["comment"] = "x" }) { DataStream = new MemoryStream("A"u8.ToArray()) });
        }

        // The size field of the extended attributes header is 1.5 GB (octal, or base-256), and its checksum is updated: the
        // reader of .NET 10 would allocate a buffer of this size before reading the attributes (fuzz regression). .NET 11 reads
        // 1 MB of metadata at most.
        var data = tar.ToArray();
        SetTarSize(data, System.Text.Encoding.Latin1.GetBytes(size));

        var allocated = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<InvalidDataException>(() => ArchiveFile.Open(new MemoryStream(data)));
        using (var reader = ArchiveReader.Create(ZipTestData.CreateForwardOnlyStream(data, 7)))
        {
            Assert.Throws<InvalidDataException>(() => reader.MoveToNextEntry());
        }

        Assert.True(GC.GetAllocatedBytesForCurrentThread() - allocated < 64 * 1024 * 1024);

        using var asyncReader = ArchiveReader.Create(ZipTestData.CreateForwardOnlyStream(data, 7));
        await Assert.ThrowsAsync<InvalidDataException>(async () => await asyncReader.MoveToNextEntryAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Tar_LongNameWhoseContentLooksLikeAHeader()
    {
        // The GNU long name entry holds the name and its NUL terminator: 512 bytes, a block that a header check could read as
        // an extended attributes header of 2 MB
        var name = new char[511];
        name.AsSpan().Fill('a');
        "000010000000".CopyTo(name.AsSpan(124));
        name[156] = 'x';
        var fullName = new string(name);

        using var tar = new MemoryStream();
        using (var writer = new System.Formats.Tar.TarWriter(tar, System.Formats.Tar.TarEntryFormat.Gnu, leaveOpen: true))
        {
            writer.WriteEntry(new System.Formats.Tar.GnuTarEntry(System.Formats.Tar.TarEntryType.RegularFile, fullName) { DataStream = new MemoryStream("A"u8.ToArray()) });
        }

        using (var archive = ArchiveFile.Open(new MemoryStream(tar.ToArray())))
        {
            Assert.Equal(fullName, Assert.Single(archive.Entries).FullName);
        }

        using var reader = ArchiveReader.Create(ZipTestData.CreateForwardOnlyStream(tar.ToArray(), 7));
        Assert.True(reader.MoveToNextEntry());
        Assert.Equal(fullName, reader.Entry!.FullName);
        Assert.False(reader.MoveToNextEntry());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tar_ContentThatLooksLikeAHeader(bool readContent)
    {
        // The content of the first file is one record that looks like an extended attributes header of 2 MB. The forward reader
        // reads it, or skips it by reading it, from a stream that is not seekable.
        var content = new byte[512];
        "000010000000"u8.CopyTo(content.AsSpan(124));
        content[156] = (byte)'x';

        using var tar = new MemoryStream();
        using (var writer = new System.Formats.Tar.TarWriter(tar, leaveOpen: true))
        {
            writer.WriteEntry(new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.RegularFile, "header.bin") { DataStream = new MemoryStream(content) });
            writer.WriteEntry(new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.RegularFile, "b.txt") { DataStream = new MemoryStream("B"u8.ToArray()) });
        }

        using (var reader = ArchiveReader.Create(ZipTestData.CreateForwardOnlyStream(tar.ToArray(), 512)))
        {
            Assert.True(reader.MoveToNextEntry());
            if (readContent)
            {
                using var stream = reader.OpenEntryStream();
                var buffer = new byte[512];
                stream.ReadExactly(buffer);
                Assert.Equal(content, buffer);
            }

            Assert.True(reader.MoveToNextEntry());
            Assert.Equal("b.txt", reader.Entry!.FullName);
            Assert.False(reader.MoveToNextEntry());
        }

        using var asyncReader = ArchiveReader.Create(ZipTestData.CreateForwardOnlyStream(tar.ToArray(), 512));
        Assert.True(await asyncReader.MoveToNextEntryAsync(TestContext.Current.CancellationToken));
        Assert.True(await asyncReader.MoveToNextEntryAsync(TestContext.Current.CancellationToken));
        Assert.Equal("b.txt", asyncReader.Entry!.FullName);
    }

    [Theory]
    [InlineData("17948023876270295701")]
    [InlineData("-17948023876270295701")]
    public void Tar_TimeOutOfTheRangeOfADate_Throws(string time)
    {
        // A number of seconds larger than a 64-bit integer. The writer reads the times of the attributes and writes its own
        // mtime: the time is written as another attribute, and the names of the two attributes are then changed
        using var tar = new MemoryStream();
        using (var writer = new System.Formats.Tar.TarWriter(tar, leaveOpen: true))
        {
            writer.WriteEntry(new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.RegularFile, "a.txt", new Dictionary<string, string>(StringComparer.Ordinal) { ["xtime"] = time }) { DataStream = new MemoryStream("A"u8.ToArray()) });
        }

        var data = tar.ToArray();
        "z"u8.CopyTo(data.AsSpan(data.AsSpan().IndexOf(" mtime="u8) + 1));
        "m"u8.CopyTo(data.AsSpan(data.AsSpan().IndexOf(" xtime="u8) + 1));

        Assert.Throws<InvalidDataException>(() => ArchiveFile.Open(new MemoryStream(data)));
        using var reader = ArchiveReader.Create(new MemoryStream(data));
        Assert.Throws<InvalidDataException>(() => reader.MoveToNextEntry());
    }

    [Theory]
    [InlineData("253402300799.5", 5_000_000)]
    [InlineData("253402300799.99999999", 9_999_999)]
    public async Task Tar_LastSecondOfTheLastYearOfADate(string time, long ticks)
    {
        var data = CreateRawTar(('x', "pax", PaxRecord("mtime", time)), ('0', "a.txt", "content"));
        Assert.Equal([("a.txt", new DateTimeOffset(9999, 12, 31, 23, 59, 59, TimeSpan.Zero).AddTicks(ticks), null, null)], await ReadTarTimes(data));
    }

    [Fact]
    public void Tar_FirstSecondAfterTheLastYearOfADate_Throws()
    {
        var data = CreateRawTar(('x', "pax", PaxRecord("mtime", "253402300800")), ('0', "a.txt", "content"));
        Assert.Throws<InvalidDataException>(() => ArchiveFile.Open(new MemoryStream(data)));
    }

    [Fact]
    public async Task Tar_CreationTime()
    {
        // ctime is the last change of the inode, not the creation of the file
        var data = CreateRawTar(
            ('x', "pax", PaxRecord("ctime", "1700000200")), ('0', "ctime", ""),
            ('x', "pax", PaxRecord("LIBARCHIVE.creationtime", "1700000300.5")), ('0', "creation", ""),
            ('x', "pax", PaxRecord("LIBARCHIVE.creationtime", "1700000300") + PaxRecord("ctime", "1700000200")), ('0', "both", ""),
            ('x', "pax", PaxRecord("LIBARCHIVE.creationtime", "999999999999999")), ('0', "out of range", ""));
        Assert.Equal(
            [
                ("ctime", RawTarTime, null, null),
                ("creation", RawTarTime, null, DateTimeOffset.FromUnixTimeMilliseconds(1700000300_500)),
                ("both", RawTarTime, null, DateTimeOffset.FromUnixTimeSeconds(1700000300)),
                ("out of range", RawTarTime, null, null),
            ],
            await ReadTarTimes(data));
    }

    [Fact]
    public async Task Tar_GlobalTimes()
    {
        var data = CreateRawTar(
            ('0', "before", ""),
            ('g', "global", PaxRecord("mtime", "100.5") + PaxRecord("atime", "200") + PaxRecord("LIBARCHIVE.creationtime", "300")),
            ('0', "global", "content"),
            ('x', "pax", PaxRecord("mtime", "1") + PaxRecord("atime", "2") + PaxRecord("LIBARCHIVE.creationtime", "3")), ('0', "own", "content"),
            ('x', "pax", PaxRecord("comment", "x")), ('5', "directory/", ""),

            // An empty value removes the global time, for one entry
            ('x', "pax", PaxRecord("mtime", "") + PaxRecord("atime", "") + PaxRecord("LIBARCHIVE.creationtime", "")), ('0', "removed", ""),
            ('0', "global again", ""),

            // The second global header only replaces the times it contains. The extended attributes before it still apply
            ('x', "pax", PaxRecord("atime", "4")), ('g', "global", PaxRecord("mtime", "101") + PaxRecord("atime", "")), ('0', "second", ""),
            ('0', "after second", ""));
        var mtime = DateTimeOffset.FromUnixTimeMilliseconds(100_500);
        var atime = DateTimeOffset.FromUnixTimeSeconds(200);
        var creationTime = DateTimeOffset.FromUnixTimeSeconds(300);
        Assert.Equal(
            [
                ("before", RawTarTime, null, null),
                ("global", mtime, atime, creationTime),
                ("own", DateTimeOffset.FromUnixTimeSeconds(1), DateTimeOffset.FromUnixTimeSeconds(2), DateTimeOffset.FromUnixTimeSeconds(3)),
                ("directory/", mtime, atime, creationTime),
                ("removed", RawTarTime, null, null),
                ("global again", mtime, atime, creationTime),
                ("second", DateTimeOffset.FromUnixTimeSeconds(101), DateTimeOffset.FromUnixTimeSeconds(4), creationTime),
                ("after second", DateTimeOffset.FromUnixTimeSeconds(101), null, creationTime),
            ],
            await ReadTarTimes(data));
    }

    [Fact]
    public async Task Tar_GlobalAttributesOtherThanTheTimesAreIgnored()
    {
        var data = CreateRawTar(
            ('g', "global", PaxRecord("path", "global") + PaxRecord("size", "1") + PaxRecord("linkpath", "target") + PaxRecord("GNU.sparse.major", "1") + PaxRecord("GNU.sparse.minor", "0") + PaxRecord("mtime", "100")),
            ('0', "a.txt", "content"));
        Assert.Equal([("a.txt", DateTimeOffset.FromUnixTimeSeconds(100), null, null)], await ReadTarTimes(data));
        using var archive = ArchiveFile.Open(new MemoryStream(data));
        Assert.Equal("content"u8.ToArray(), Read(archive.Entries[0]));
    }

    [Fact]
    public async Task Tar_GlobalAttributesThatCannotBeUsedAreIgnored()
    {
        foreach (var attributes in new[]
        {
            "",
            "not a record",
            "99 mtime=100\n",
            PaxRecord("mtime", "100") + "x",
            PaxRecord("mtime", "100") + PaxRecord("size", "x"),
            PaxRecord("mtime", "253402300800"),
            PaxRecord("mtime", "-99999999999999999999"),
            PaxRecord("mtime", "x") + PaxRecord("atime", "x") + PaxRecord("LIBARCHIVE.creationtime", "x"),

            // Larger than the largest attributes (1 MiB)
            PaxRecord("mtime", "100") + PaxRecord("comment", new string('x', 1024 * 1024)),
        })
        {
            var data = CreateRawTar(('g', "global", attributes), ('0', "a.txt", "content"), ('0', "b.txt", ""));
            Assert.Equal([("a.txt", RawTarTime, null, null), ("b.txt", RawTarTime, null, null)], await ReadTarTimes(data));
        }
    }

    [Fact]
    public async Task Tar_EndsAfterGlobalAttributes()
    {
        var file = CreateRawTar(('0', "a.txt", "content"))[..1024];
        var global = CreateRawTar(('g', "global", PaxRecord("mtime", "100")))[..1024];
        var contentLength = PaxRecord("mtime", "100").Length;

        // Like the end of an entry, the padding of the attributes is optional
        foreach (var length in new[] { 1024, 512 + contentLength })
        {
            Assert.Equal([("a.txt", RawTarTime, null, null)], await ReadTarTimes([.. file, .. global[..length]]));
        }

        byte[] truncated = [.. file, .. global[..(512 + contentLength - 1)]];
        Assert.Throws<InvalidDataException>(() => ArchiveFile.Open(new MemoryStream(truncated)));
        using var reader = ArchiveReader.Create(ZipTestData.CreateForwardOnlyStream(truncated, 100));
        Assert.True(reader.MoveToNextEntry());
        Assert.Throws<InvalidDataException>(() => reader.MoveToNextEntry());
    }

    [Fact]
    public async Task Tar_GlobalAccessTime_GnuFormat()
    {
        // The header of the GNU format has an access time
        using var tar = new MemoryStream();
        using (var writer = new TarWriter(tar, TarEntryFormat.Gnu, leaveOpen: true))
        {
            writer.WriteEntry(new GnuTarEntry(TarEntryType.RegularFile, "a.txt") { ModificationTime = RawTarTime, AccessTime = RawTarTime.AddDays(1) });
        }

        foreach (var (attributes, expected) in new[]
        {
            (PaxRecord("atime", "200"), DateTimeOffset.FromUnixTimeSeconds(200)),
            (PaxRecord("atime", "x"), RawTarTime.AddDays(1)),
            (PaxRecord("atime", ""), RawTarTime.AddDays(1)),
            (PaxRecord("comment", "x"), RawTarTime.AddDays(1)),
        })
        {
            byte[] data = [.. CreateRawTar(('g', "global", attributes))[..1024], .. tar.ToArray()];
            Assert.Equal([("a.txt", RawTarTime, expected, null)], await ReadTarTimes(data));
        }
    }

    /// <summary>The modification time in the headers of <see cref="CreateRawTar"/>.</summary>
    private static readonly DateTimeOffset RawTarTime = DateTimeOffset.FromUnixTimeSeconds(777);

    /// <summary>Creates a tar archive from its records, which <see cref="TarWriter"/> may not accept.</summary>
    private static byte[] CreateRawTar(params (char Type, string Name, string Content)[] records)
    {
        using var data = new MemoryStream();
        foreach (var (type, name, content) in records)
        {
            var header = new byte[512];
            Encoding.ASCII.GetBytes(name, header);
            Encoding.ASCII.GetBytes(Convert.ToString(content.Length, 8).PadLeft(11, '0'), header.AsSpan(124));
            Encoding.ASCII.GetBytes(Convert.ToString(RawTarTime.ToUnixTimeSeconds(), 8).PadLeft(11, '0'), header.AsSpan(136));
            header[156] = (byte)type;
            "ustar\000"u8.CopyTo(header.AsSpan(257));
            UpdateTarChecksum(header);
            data.Write(header);
            data.Write(Encoding.ASCII.GetBytes(content));
            data.Write(new byte[-content.Length & 511]);
        }

        data.Write(new byte[1024]);
        return data.ToArray();
    }

    /// <summary>Creates a record of the extended attributes, whose length counts its own digits.</summary>
    private static string PaxRecord(string key, string value)
    {
        var length = key.Length + value.Length + 3;
        var digits = 1;
        while ((length + digits).ToString(CultureInfo.InvariantCulture).Length != digits)
        {
            digits++;
        }

        return string.Create(CultureInfo.InvariantCulture, $"{length + digits} {key}={value}\n");
    }

    /// <summary>Gets the times of the entries of a tar archive, and checks that the forward reader returns the same ones.</summary>
    private static async Task<List<(string Name, DateTimeOffset? LastWriteTime, DateTimeOffset? LastAccessTime, DateTimeOffset? CreationTime)>> ReadTarTimes(byte[] data)
    {
        using var archive = ArchiveFile.Open(new MemoryStream(data));
        var expected = archive.Entries.Select(GetTimes).ToList();
        foreach (var stream in new Stream[] { new MemoryStream(data), ZipTestData.CreateForwardOnlyStream(data, 100) })
        {
            await using var reader = ArchiveReader.Create(stream);
            var actual = new List<(string, DateTimeOffset?, DateTimeOffset?, DateTimeOffset?)>();
            while (actual.Count % 2 is 0 ? reader.MoveToNextEntry() : await reader.MoveToNextEntryAsync(TestContext.Current.CancellationToken))
            {
                actual.Add(GetTimes(reader.Entry!));
            }

            Assert.Equal(expected, actual);
        }

        return expected;

        static (string, DateTimeOffset?, DateTimeOffset?, DateTimeOffset?) GetTimes(ArchiveEntry entry) => (entry.FullName, entry.LastWriteTime, entry.LastAccessTime, entry.CreationTime);
    }

    [Fact]
    public void Open_LeaveOpen()
    {
        using var stream = File.OpenRead(GetPath("Archive/sample.tar.bz2"));
        using (var archive = ArchiveFile.Open(stream, leaveOpen: true))
        {
            Assert.HasCount(6, archive.Entries);
        }

        Assert.True(stream.CanRead);
    }

    [Fact]
    public void ExtractToDirectory_Tar()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            ArchiveFile.ExtractToDirectory(GetPath("Archive/sample.tar.xz"), directory.FullName);
            Assert.Equal("Hello, archive!\n", File.ReadAllText(Path.Combine(directory.FullName, "hello.txt")));
            Assert.Equal("nested\n", File.ReadAllText(Path.Combine(directory.FullName, "docs", "sub", "nested.txt")));
            Assert.Equal(new DateTime(2024, 1, 2, 8, 4, 5, DateTimeKind.Utc), File.GetLastWriteTimeUtc(Path.Combine(directory.FullName, "hello.txt")));
            var link = new FileInfo(Path.Combine(directory.FullName, "link-to-hello"));
            Assert.Equal("hello.txt", link.LinkTarget);
            Assert.Throws<IOException>(() => ArchiveFile.ExtractToDirectory(GetPath("Archive/sample.tar.xz"), directory.FullName));
            ArchiveFile.ExtractToDirectory(GetPath("Archive/sample.tar.xz"), directory.FullName, overwriteFiles: true);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ExtractToDirectoryAsync_HardLink()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            await ArchiveFile.ExtractToDirectoryAsync(GetPath("Archive/hardlink.tar"), directory.FullName, cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal("shared content\n", await File.ReadAllTextAsync(Path.Combine(directory.FullName, "copy.txt"), TestContext.Current.CancellationToken));

            using var reader = ArchiveReader.Create(GetPath("Archive/hardlink.tar"));
            var target = Path.Combine(directory.FullName, "forward");
            reader.ExtractToDirectory(target);
            Assert.Equal("shared content\n", await File.ReadAllTextAsync(Path.Combine(target, "copy.txt"), TestContext.Current.CancellationToken));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("Archive/traversal.tar")]
    [InlineData("Archive/symlink-escape.tar")]
    [InlineData("Archive/symlink-chain.tar")]
    public void ExtractToDirectory_RejectsPathsOutsideOfTheDirectory(string name)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var destination = Path.Combine(directory.FullName, "out");
            Assert.Throws<IOException>(() => ArchiveFile.ExtractToDirectory(GetPath(name), destination));
            Assert.False(File.Exists(Path.Combine(directory.FullName, "evil.txt")));

            using var reader = ArchiveReader.Create(GetPath(name));
            Assert.Throws<IOException>(() => reader.ExtractToDirectory(destination, overwriteFiles: true));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("c", "b/..")]
    [InlineData("d", "b/b/b/b/b/b/b/b/b/b/b/b/../../../../../../../../../../../../outside.txt")]
    [InlineData("sub/d", "../b/sub2/..")]
    [InlineData("e", "missing/..")]
    public async Task ExtractToDirectory_RejectsLinksThatGoUpThroughALink(string name, string target)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            using var tar = new MemoryStream();
            using (var writer = new System.Formats.Tar.TarWriter(tar, leaveOpen: true))
            {
                writer.WriteEntry(new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.Directory, "sub"));
                writer.WriteEntry(new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.SymbolicLink, "b") { LinkName = "." });
                writer.WriteEntry(new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.SymbolicLink, name) { LinkName = target });
            }

            var data = tar.ToArray();
            var destination = Path.Combine(directory.FullName, "out");
            using (var archive = ArchiveFile.Open(new MemoryStream(data)))
            {
                Assert.Throws<IOException>(() => archive.ExtractToDirectory(destination));
            }

            Assert.Null(new FileInfo(Path.Combine(destination, name)).LinkTarget);

            var asyncDestination = Path.Combine(directory.FullName, "async");
            using (var reader = ArchiveReader.Create(new MemoryStream(data)))
            {
                await Assert.ThrowsAsync<IOException>(() => reader.ExtractToDirectoryAsync(asyncDestination, cancellationToken: TestContext.Current.CancellationToken));
            }

            Assert.Null(new FileInfo(Path.Combine(asyncDestination, name)).LinkTarget);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ExtractToDirectory_AllowsLinksThroughALinkThatDoNotGoUp()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            using var tar = new MemoryStream();
            using (var writer = new System.Formats.Tar.TarWriter(tar, leaveOpen: true))
            {
                writer.WriteEntry(new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.Directory, "sub"));
                writer.WriteEntry(new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.RegularFile, "hello.txt") { DataStream = new MemoryStream("Hello"u8.ToArray()) });
                writer.WriteEntry(new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.SymbolicLink, "b") { LinkName = "." });
                writer.WriteEntry(new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.SymbolicLink, "c") { LinkName = "b/b/hello.txt" });
                writer.WriteEntry(new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.SymbolicLink, "sub/d") { LinkName = "../sub/../hello.txt" });
            }

            var data = tar.ToArray();
            var destination = Path.Combine(directory.FullName, "out");
            using (var archive = ArchiveFile.Open(new MemoryStream(data)))
            {
                archive.ExtractToDirectory(destination);
            }

            Assert.Equal("Hello", File.ReadAllText(Path.Combine(destination, "c")));
            Assert.Equal("Hello", File.ReadAllText(Path.Combine(destination, "sub", "d")));

            var asyncDestination = Path.Combine(directory.FullName, "async");
            using (var reader = ArchiveReader.Create(new MemoryStream(data)))
            {
                await reader.ExtractToDirectoryAsync(asyncDestination, cancellationToken: TestContext.Current.CancellationToken);
            }

            Assert.Equal("Hello", await File.ReadAllTextAsync(Path.Combine(asyncDestination, "c"), TestContext.Current.CancellationToken));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void ExtractToDirectory_ReplacesALinkInsteadOfWritingToItsTarget()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var outside = Path.Combine(directory.FullName, "outside.txt");
            File.WriteAllText(outside, "unchanged");
            var destination = Directory.CreateDirectory(Path.Combine(directory.FullName, "out")).FullName;
            File.CreateSymbolicLink(Path.Combine(destination, "hello.txt"), outside);

            Assert.Throws<IOException>(() => ArchiveFile.ExtractToDirectory(GetPath("Archive/sample.tar"), destination));
            ArchiveFile.ExtractToDirectory(GetPath("Archive/sample.tar"), destination, overwriteFiles: true);

            Assert.Equal("unchanged", File.ReadAllText(outside));
            Assert.Null(new FileInfo(Path.Combine(destination, "hello.txt")).LinkTarget);
            Assert.Equal("Hello, archive!\n", File.ReadAllText(Path.Combine(destination, "hello.txt")));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void DetectFormat_ExecutableThatContainsTheEndOfCentralDirectorySignature()
    {
        // "MZ", then data that contain "PK\u0005\u0006" without being the end of central directory record that ends a zip file
        byte[] data = [(byte)'M', (byte)'Z', .. new byte[100], (byte)'P', (byte)'K', 5, 6, .. new byte[100]];
        using var stream = new MemoryStream(data);
        Assert.Equal(new ArchiveFormatInfo(ArchiveFormat.Unknown, CompressionFormat.None), ArchiveFile.DetectFormat(stream));
    }

    [Theory]
    [InlineData("./")]
    [InlineData(".")]
    public void ExtractToDirectory_RootEntry(string rootName)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            using var tar = new MemoryStream();
            using (var writer = new System.Formats.Tar.TarWriter(tar, leaveOpen: true))
            {
                writer.WriteEntry(new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.Directory, rootName));
                writer.WriteEntry(new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.RegularFile, "./hello.txt") { DataStream = new MemoryStream("Hello"u8.ToArray()) });
            }

            tar.Position = 0;
            using (var archive = ArchiveFile.Open(tar, leaveOpen: true))
            {
                archive.ExtractToDirectory(directory.FullName, overwriteFiles: true);
            }

            Assert.Equal("Hello", File.ReadAllText(Path.Combine(directory.FullName, "hello.txt")));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void ExtractToDirectory_RejectsASiblingWithTheNameOfTheRootInAnotherCase()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            using var tar = new MemoryStream();
            using (var writer = new System.Formats.Tar.TarWriter(tar, leaveOpen: true))
            {
                writer.WriteEntry(new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.RegularFile, "../OUT/evil.txt") { DataStream = new MemoryStream("evil"u8.ToArray()) });
            }

            tar.Position = 0;
            using var archive = ArchiveFile.Open(tar, leaveOpen: true);
            Assert.Throws<IOException>(() => archive.ExtractToDirectory(Path.Combine(directory.FullName, "out")));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void ExtractToDirectory_RootOfTheFileSystem()
    {
        using var directory = new ExtractionDirectory();
        var root = Path.GetPathRoot(directory.Path)!;
        var name = Path.GetRelativePath(root, directory.Path).Replace('\\', '/') + "/file.txt";
        using var archive = ArchiveFile.Open(new MemoryStream(CreateTar(TarFile(name, "content"))));

        archive.ExtractToDirectory(root);

        Assert.Equal("content", File.ReadAllText(Path.Combine(directory.Path, "file.txt")));
    }

    [Theory]
    [InlineData(100, false)]
    [InlineData(100, true)]
    [InlineData(1_000_000, false)]
    [InlineData(1_000_000, true)]
    public async Task ExtractToDirectory_InvalidContent_KeepsTheExistingFile(int length, bool async)
    {
        using var directory = new ExtractionDirectory();
        var data = CreateCorruptedZip(length);
        var path = Path.Combine(directory.Path, "file.bin");

        await ExtractAsync(overwriteFiles: false);
        Assert.Empty(Directory.GetFileSystemEntries(directory.Path));

        await File.WriteAllTextAsync(path, "existing", TestContext.Current.CancellationToken);
        await ExtractAsync(overwriteFiles: true);
        Assert.Equal("existing", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        Assert.Equal([path], Directory.GetFileSystemEntries(directory.Path));

        using var zip = new ZipArchive(new MemoryStream(data));
        if (async)
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => zip.Entries[0].ExtractToFileAsync(path, overwrite: true, TestContext.Current.CancellationToken));
        }
        else
        {
            Assert.Throws<InvalidDataException>(() => zip.Entries[0].ExtractToFile(path, overwrite: true));
        }

        Assert.Equal("existing", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        Assert.Equal([path], Directory.GetFileSystemEntries(directory.Path));

        async Task ExtractAsync(bool overwriteFiles)
        {
            using var archive = new ZipArchive(new MemoryStream(data));
            if (async)
            {
                await Assert.ThrowsAsync<InvalidDataException>(() => archive.ExtractToDirectoryAsync(directory.Path, overwriteFiles, TestContext.Current.CancellationToken));
            }
            else
            {
                Assert.Throws<InvalidDataException>(() => archive.ExtractToDirectory(directory.Path, overwriteFiles));
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExtractToDirectoryAsync_Cancelled_KeepsTheExistingFile(bool overwriteFiles)
    {
        using var directory = new ExtractionDirectory();
        var path = Path.Combine(directory.Path, "file.bin");
        if (overwriteFiles)
        {
            await File.WriteAllTextAsync(path, "existing", TestContext.Current.CancellationToken);
        }

        var temporaryFiles = 0;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var stream = new CallbackStream(CreateTar(TarFile("file.bin", new string('a', 1_000_000))), 500_000, () =>
        {
            temporaryFiles = Directory.GetFiles(directory.Path, "*.tmp").Length;
            cancellation.Cancel();
        });
        using var reader = ArchiveReader.Create(stream);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.ExtractToDirectoryAsync(directory.Path, overwriteFiles, cancellation.Token));

        Assert.Equal(1, temporaryFiles);
        Assert.Equal(overwriteFiles ? [path] : [], Directory.GetFileSystemEntries(directory.Path));
        if (overwriteFiles)
        {
            Assert.Equal("existing", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        }
    }

    [Fact]
    public void ExtractToDirectory_ADirectoryExistsAtThePathOfAFile()
    {
        using var directory = new ExtractionDirectory();
        Directory.CreateDirectory(Path.Combine(directory.Path, "file"));
        Directory.CreateDirectory(Path.Combine(directory.Path, "link"));
        Directory.CreateDirectory(Path.Combine(directory.Path, "hardlink"));
        System.Formats.Tar.TarEntry[] entries = [TarFile("file", "content"), TarSymbolicLink("link", "source"), TarHardLink("hardlink", "source")];
        foreach (var entry in entries)
        {
            using var archive = ArchiveFile.Open(new MemoryStream(CreateTar(TarFile("source", "source"), entry)));
            Assert.Throws<IOException>(() => archive.ExtractToDirectory(directory.Path, overwriteFiles: true));
            Assert.True(Directory.Exists(Path.Combine(directory.Path, entry.Name)));
            Assert.Null(new DirectoryInfo(Path.Combine(directory.Path, entry.Name)).LinkTarget);
        }

        Assert.HasCount(4, Directory.GetFileSystemEntries(directory.Path));
    }

    [Fact, RunIf(TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void ExtractToDirectory_Permissions()
    {
        using var directory = new ExtractionDirectory();
        var time = new DateTimeOffset(2024, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var data = CreateTar(
            // A directory that is listed before, and one that is listed after, the read-only directories it contains
            TarDirectory("before", "r-x------", time),
            TarDirectory("before/sub", "r-xr-x---", time),
            TarFile("before/sub/file.txt", "content", "r--r-----"),
            TarFile("after/sub/file.txt", "content", "rwxr-xr-x"),
            TarDirectory("after/sub", "---------", time),
            TarDirectory("after/sub", "r-xr-xr-x", time),
            TarDirectory("after", "r-x------", time));

        // The second extraction replaces the read-only files of the read-only directories
        for (var i = 0; i < 2; i++)
        {
            using var archive = ArchiveFile.Open(new MemoryStream(data));
            archive.ExtractToDirectory(directory.Path, overwriteFiles: i > 0);
            Assert.Equal("r-x------", GetMode("before"));
            Assert.Equal("r-xr-x---", GetMode("before/sub"));
            Assert.Equal("r--r-----", GetMode("before/sub/file.txt"));
            Assert.Equal("r-x------", GetMode("after"));
            Assert.Equal("r-xr-xr-x", GetMode("after/sub"));
            Assert.Equal("rwxr-xr-x", GetMode("after/sub/file.txt"));
            foreach (var name in new[] { "before", "before/sub", "after", "after/sub" })
            {
                Assert.Equal(time.UtcDateTime, Directory.GetLastWriteTimeUtc(Path.Combine(directory.Path, name)));
            }

            if (i is 0)
            {
                // The entries of these directories come after their files, so nothing makes them writable before
                File.SetUnixFileMode(Path.Combine(directory.Path, "after"), ParseMode("rwx------"));
                File.SetUnixFileMode(Path.Combine(directory.Path, "after/sub"), ParseMode("rwx------"));
            }
        }

        string GetMode(string name) => FormatMode(File.GetUnixFileMode(Path.Combine(directory.Path, name)));
    }

    [Theory, RunIf(TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    [InlineData(false)]
    [InlineData(true)]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public async Task ExtractToDirectory_ContentIsPrivateWhileItIsWritten(bool async)
    {
        using var directory = new ExtractionDirectory();
        List<string> modes = [];
        var data = CreateTar(TarDirectory("private", "rwx------"), TarFile("private/file.bin", new string('a', 1_000_000), "rw-r-----"));
        using var stream = new CallbackStream(data, 500_000, () =>
        {
            modes.Add(FormatMode(File.GetUnixFileMode(Path.Combine(directory.Path, "private"))));
            modes.AddRange(Directory.GetFiles(Path.Combine(directory.Path, "private")).Select(path => FormatMode(File.GetUnixFileMode(path))));
        });
        using var reader = ArchiveReader.Create(stream);
        if (async)
        {
            await reader.ExtractToDirectoryAsync(directory.Path, cancellationToken: TestContext.Current.CancellationToken);
        }
        else
        {
            reader.ExtractToDirectory(directory.Path);
        }

        // The directory, the temporary file, and the file that reserves the name
        Assert.Equal(["rwx------", "rw-------", "rw-------"], modes);
        Assert.Equal("rw-r-----", FormatMode(File.GetUnixFileMode(Path.Combine(directory.Path, "private", "file.bin"))));
        Assert.HasCount(1, Directory.GetFiles(Path.Combine(directory.Path, "private")));
    }

    [Fact, RunIf(TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void ExtractToDirectory_WithoutPermissions_KeepsTheOnesOfTheExistingFile()
    {
        using var directory = new ExtractionDirectory();
        var path = Path.Combine(directory.Path, "file.txt");
        File.WriteAllText(path, "existing");
        File.SetUnixFileMode(path, ParseMode("rw-------"));
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var content = archive.CreateEntry("file.txt").Open();
            content.Write("new"u8);
        }

        stream.Position = 0;
        using (var archive = new ZipArchive(stream))
        {
            Assert.Null(archive.Entries[0].UnixFileMode);
            archive.ExtractToDirectory(directory.Path, overwriteFiles: true);
        }

        Assert.Equal("new", File.ReadAllText(path));
        Assert.Equal("rw-------", FormatMode(File.GetUnixFileMode(path)));
    }

    [Fact, RunIf(TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void ExtractToDirectory_TheMetadataOfADirectoryAreNotSetThroughALink()
    {
        using var directory = new ExtractionDirectory();
        var outside = Directory.CreateDirectory(Path.Combine(directory.Path, "outside")).FullName;
        File.SetUnixFileMode(outside, ParseMode("rwx------"));
        var time = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        Directory.SetLastWriteTimeUtc(outside, time);
        var destination = Directory.CreateDirectory(Path.Combine(directory.Path, "out")).FullName;
        File.CreateSymbolicLink(Path.Combine(destination, "existing"), outside);

        using var archive = ArchiveFile.Open(new MemoryStream(CreateTar(TarDirectory("existing", "rwxrwxrwx"))));
        archive.ExtractToDirectory(destination, overwriteFiles: true);

        Assert.Equal("rwx------", FormatMode(File.GetUnixFileMode(outside)));
        Assert.Equal(time, Directory.GetLastWriteTimeUtc(outside));
    }

    [Fact, RunIf(TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void TemporaryFileIsPrivate()
    {
        using var stream = Internals.IO.TemporaryFileStream.Create();
        Assert.Equal("rw-------", FormatMode(File.GetUnixFileMode(stream.Name)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExtractToDirectory_CreatesHardLinks(bool async)
    {
        using var directory = new ExtractionDirectory();
        var data = CreateTar(TarFile("dir/file.txt", "content"), TarHardLink("link1.txt", "dir/file.txt"), TarHardLink("dir/link2.txt", "./link1.txt"), TarHardLink("link1.txt", "dir/file.txt"));
        var options = new ArchiveExtractionOptions { OverwriteFiles = true, MaxTotalSize = 7 };

        // The second extraction replaces the links of the first one
        for (var i = 0; i < 2; i++)
        {
            using var reader = ArchiveReader.Create(new MemoryStream(data));
            if (async)
            {
                await reader.ExtractToDirectoryAsync(directory.Path, options, TestContext.Current.CancellationToken);
            }
            else
            {
                reader.ExtractToDirectory(directory.Path, options);
            }

            Assert.HasCount(4, Directory.GetFileSystemEntries(directory.Path, "*", SearchOption.AllDirectories));
            Assert.Equal("content", await File.ReadAllTextAsync(Path.Combine(directory.Path, "link1.txt"), TestContext.Current.CancellationToken));
        }

        // The three files share their content
        await File.WriteAllTextAsync(Path.Combine(directory.Path, "dir", "file.txt"), "changed", TestContext.Current.CancellationToken);
        Assert.Equal("changed", await File.ReadAllTextAsync(Path.Combine(directory.Path, "link1.txt"), TestContext.Current.CancellationToken));
        Assert.Equal("changed", await File.ReadAllTextAsync(Path.Combine(directory.Path, "dir", "link2.txt"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void HardLink_TryCreate()
    {
        using var directory = new ExtractionDirectory();
        var target = Path.Combine(directory.Path, "file \u00E9.txt");
        var link = Path.Combine(directory.Path, "link.txt");
        Assert.False(Internals.IO.HardLink.TryCreate(link, target));
        File.WriteAllText(target, "content");
        Assert.True(Internals.IO.HardLink.TryCreate(link, target));
        Assert.Equal("content", File.ReadAllText(link));
        Assert.False(Internals.IO.HardLink.TryCreate(link, target));
    }

    [Fact]
    public void ExtractToDirectory_AFileReplacedAfterAHardLinkDoesNotChangeTheLink()
    {
        using var directory = new ExtractionDirectory();
        using var archive = ArchiveFile.Open(new MemoryStream(CreateTar(TarFile("file.txt", "first"), TarHardLink("link.txt", "file.txt"), TarFile("file.txt", "second"))));

        archive.ExtractToDirectory(directory.Path, overwriteFiles: true);

        Assert.Equal("second", File.ReadAllText(Path.Combine(directory.Path, "file.txt")));
        Assert.Equal("first", File.ReadAllText(Path.Combine(directory.Path, "link.txt")));
    }

    [Fact]
    public void ExtractToDirectory_AHardLinkToAFileThatTheArchiveDoesNotContainIsACopy()
    {
        using var directory = new ExtractionDirectory();
        var existing = Path.Combine(directory.Path, "existing.txt");
        File.WriteAllText(existing, "existing");
        var time = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(existing, time);
        var data = CreateTar(TarHardLink("link.txt", "existing.txt"));
        using (var archive = ArchiveFile.Open(new MemoryStream(data)))
        {
            Assert.Throws<InvalidDataException>(() => archive.ExtractToDirectory(directory.Path, new ArchiveExtractionOptions { MaxTotalSize = 7 }));
            Assert.Equal([existing], Directory.GetFileSystemEntries(directory.Path));
            archive.ExtractToDirectory(directory.Path, new ArchiveExtractionOptions { MaxTotalSize = 8 });
        }

        var link = Path.Combine(directory.Path, "link.txt");
        Assert.Equal("existing", File.ReadAllText(link));
        Assert.Equal(time, File.GetLastWriteTimeUtc(existing));
        File.WriteAllText(link, "changed");
        Assert.Equal("existing", File.ReadAllText(existing));
    }

    [Theory]
    [InlineData("../outside.txt")]
    [InlineData("link/../../outside.txt")]
    [InlineData("link/file.txt")]
    [InlineData("link-to-file")]
    [InlineData("missing.txt")]
    [InlineData("dir")]
    [InlineData("/file.txt")]
    [InlineData("")]
    public void ExtractToDirectory_RejectsHardLinks(string target)
    {
        using var directory = new ExtractionDirectory();
        File.WriteAllText(Path.Combine(directory.Path, "outside.txt"), "outside");
        var destination = Path.Combine(directory.Path, "out");
        var data = CreateTar(TarFile("dir/file.txt", "content"), TarSymbolicLink("link", "dir"), TarSymbolicLink("link-to-file", "dir/file.txt"), TarHardLink("hardlink.txt", "dir/file.txt"));
        SetTargetOfLastLink(data, target);
        foreach (var overwriteFiles in new[] { false, true })
        {
            using var reader = ArchiveReader.Create(new MemoryStream(data));
            Assert.Throws<IOException>(() => reader.ExtractToDirectory(destination, overwriteFiles));
            Assert.False(File.Exists(Path.Combine(destination, "hardlink.txt")));
        }
    }

    [Theory]
    [InlineData("link/evil.txt")]
    [InlineData("link/sub/evil.txt")]
    [InlineData("LINK/evil.txt")]
    public void ExtractToDirectory_RejectsFilesWrittenThroughALink(string name)
    {
        using var directory = new ExtractionDirectory();
        Directory.CreateDirectory(Path.Combine(directory.Path, "case"));
        if (!Directory.Exists(Path.Combine(directory.Path, "CASE")) && name.StartsWith("LINK", StringComparison.Ordinal))
            return;

        using var archive = ArchiveFile.Open(new MemoryStream(CreateTar(TarDirectory("dir"), TarSymbolicLink("link", "dir"), TarFile(name, "evil"))));
        Assert.Throws<IOException>(() => archive.ExtractToDirectory(directory.Path, overwriteFiles: true));
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(directory.Path, "dir")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("/")]
    [InlineData("..")]
    public void ExtractToDirectory_RejectsSymbolicLinks(string target)
    {
        using var directory = new ExtractionDirectory();
        var destination = Path.Combine(directory.Path, "out");
        var data = CreateTar(TarSymbolicLink("link", "placeholder"));
        SetTargetOfLastLink(data, target);
        using var archive = ArchiveFile.Open(new MemoryStream(data));
        Assert.Throws<IOException>(() => archive.ExtractToDirectory(destination, overwriteFiles: true));
        Assert.Empty(Directory.GetFileSystemEntries(destination));
    }

    [Theory]
    [InlineData("name")]
    [InlineData("symbolic link")]
    [InlineData("hard link")]
    public void ExtractToDirectory_RejectsLongPathsWithoutCopyingThemForEachDirectory(string kind)
    {
        var path = string.Concat(Enumerable.Repeat("a/", 100_000)) + "f";
        System.Formats.Tar.TarEntry entry = kind switch
        {
            "name" => new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.RegularFile, path),
            "symbolic link" => new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.SymbolicLink, "link") { LinkName = path },
            _ => new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.HardLink, "link") { LinkName = path },
        };

        using var directory = new ExtractionDirectory();
        using var archive = ArchiveFile.Open(new MemoryStream(CreateTar(entry)));
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        Assert.ThrowsAny<IOException>(() => archive.ExtractToDirectory(directory.Path));
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;

        // A copy of the path for each directory takes 20 GB
        Assert.True(allocated < 200_000_000, $"{allocated} bytes are allocated");
        Assert.Empty(Directory.GetFileSystemEntries(directory.Path));
    }

    [Theory]
    [InlineData("name")]
    [InlineData("symbolic link")]
    [InlineData("hard link")]
    public void ExtractToDirectory_ChecksTheDirectoriesOfManyEntriesOnce(string kind)
    {
        // Creating a link needs a privilege on Windows
        global::Xunit.Assert.SkipWhen(OperatingSystem.IsWindows() && kind is "symbolic link", "The test process may not have the privilege");
        const int Count = 200;
        var parent = string.Concat(Enumerable.Repeat("a/", 200));
        var entries = Enumerable.Range(0, Count).Select(i => (System.Formats.Tar.TarEntry)(kind switch
        {
            "name" => new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.RegularFile, $"{parent}{i}"),
            "symbolic link" => new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.SymbolicLink, $"{i}") { LinkName = $"{parent}../a/f" },
            _ => new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.HardLink, $"{i}") { LinkName = $"{parent}f" },
        }));
        using var directory = new ExtractionDirectory();
        using var archive = ArchiveFile.Open(new MemoryStream(CreateTar([new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.RegularFile, $"{parent}f"), .. entries])));
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        archive.ExtractToDirectory(directory.Path);
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;

        // Checking each directory for each entry allocates its path: more than 25 MB
        Assert.True(allocated < 10_000_000, $"{allocated} bytes are allocated");
        Assert.True(File.Exists(Path.Combine(directory.Path, kind is "name" ? $"{parent}{Count - 1}" : $"{Count - 1}")));
    }

    [Fact]
    public void ExtractToDirectory_RejectsAPathThroughALinkAfterItsDirectoriesAreChecked()
    {
        global::Xunit.Assert.SkipWhen(OperatingSystem.IsWindows(), "The test process may not have the privilege");
        foreach (var last in new[] { TarFile("a/b/link/evil.txt", "evil"), TarSymbolicLink("a/other", "b/link/../../../evil"), TarSymbolicLink("a/other", "b/../../../evil") })
        {
            using var directory = new ExtractionDirectory();
            var destination = Path.Combine(directory.Path, "out");
            using var archive = ArchiveFile.Open(new MemoryStream(CreateTar(TarFile("a/b/c.txt", "c"), TarSymbolicLink("a/b/link", "../.."), TarFile("a/b/d.txt", "d"), last)));
            Assert.Throws<IOException>(() => archive.ExtractToDirectory(destination));
            Assert.HasCount(1, Directory.GetFileSystemEntries(directory.Path));
            Assert.HasCount(1, Directory.GetFileSystemEntries(destination));
        }
    }

    [Fact]
    public void ExtractToDirectory_ALinkReplacesAFileAndAFileReplacesALink()
    {
        using var directory = new ExtractionDirectory();
        var data = CreateTar(
            TarFile("a.txt", "a"),
            TarFile("b.txt", "b"),
            TarSymbolicLink("b.txt", "a.txt"),
            TarFile("b.txt", "replaced"),
            TarSymbolicLink("c.txt", "b.txt"),
            TarHardLink("c.txt", "a.txt"));
        using var archive = ArchiveFile.Open(new MemoryStream(data));

        archive.ExtractToDirectory(directory.Path, overwriteFiles: true);

        Assert.Equal("a", File.ReadAllText(Path.Combine(directory.Path, "a.txt")));
        Assert.Equal("replaced", File.ReadAllText(Path.Combine(directory.Path, "b.txt")));
        Assert.Equal("a", File.ReadAllText(Path.Combine(directory.Path, "c.txt")));
        Assert.Null(new FileInfo(Path.Combine(directory.Path, "c.txt")).LinkTarget);
        Assert.HasCount(3, Directory.GetFileSystemEntries(directory.Path));
    }

    [Theory, RunIf(TestOperatingSystems.Windows)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExtractToDirectory_LinksToDirectories(bool async)
    {
        using var directory = new ExtractionDirectory();
        var data = CreateTar(
            TarSymbolicLink("chain", "early"),
            TarSymbolicLink("early", "dir/sub"),
            TarSymbolicLink("to-file", "dir/sub/file.txt"),
            TarSymbolicLink("missing", "nothing"),
            TarFile("dir/sub/file.txt", "content"),
            TarSymbolicLink("late", "dir/sub"),
            TarSymbolicLink("through", "early/deep"),
            TarDirectory("dir/sub/deep"));

        // The second extraction replaces the links to directories
        for (var i = 0; i < 2; i++)
        {
            using var archive = ArchiveFile.Open(new MemoryStream(data));
            if (async)
            {
                await archive.ExtractToDirectoryAsync(directory.Path, overwriteFiles: i > 0, TestContext.Current.CancellationToken);
            }
            else
            {
                archive.ExtractToDirectory(directory.Path, overwriteFiles: i > 0);
            }

            foreach (var name in new[] { "chain", "early", "late", "through" })
            {
                Assert.True(Directory.Exists(Path.Combine(directory.Path, name)), name);
                Assert.True(File.GetAttributes(Path.Combine(directory.Path, name)).HasFlag(FileAttributes.Directory | FileAttributes.ReparsePoint), name);
            }

            Assert.Equal(@"dir\sub", new DirectoryInfo(Path.Combine(directory.Path, "early")).LinkTarget);
            Assert.Equal("content", await File.ReadAllTextAsync(Path.Combine(directory.Path, "chain", "file.txt"), TestContext.Current.CancellationToken));
            Assert.Equal("content", await File.ReadAllTextAsync(Path.Combine(directory.Path, "to-file"), TestContext.Current.CancellationToken));
            Assert.False(File.GetAttributes(Path.Combine(directory.Path, "to-file")).HasFlag(FileAttributes.Directory));
            Assert.False(File.GetAttributes(Path.Combine(directory.Path, "missing")).HasFlag(FileAttributes.Directory));
        }

        // A file replaces a link to a directory, and does not change the directory
        using (var archive = ArchiveFile.Open(new MemoryStream(CreateTar(TarFile("early", "file"), TarFile("late", new string('a', 1_000_000)), TarHardLink("through", "early")))))
        {
            archive.ExtractToDirectory(directory.Path, overwriteFiles: true);
        }

        Assert.Equal("file", await File.ReadAllTextAsync(Path.Combine(directory.Path, "early"), TestContext.Current.CancellationToken));
        Assert.Equal("file", await File.ReadAllTextAsync(Path.Combine(directory.Path, "through"), TestContext.Current.CancellationToken));
        Assert.Equal(1_000_000, new FileInfo(Path.Combine(directory.Path, "late")).Length);
        Assert.Equal("content", await File.ReadAllTextAsync(Path.Combine(directory.Path, "dir", "sub", "file.txt"), TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("dir\\file.txt", "dir\\file.txt")]
    [InlineData("existing.txt:Zone.Identifier", "existing.txt_Zone.Identifier")]
    [InlineData("a<b>c\"d|e?f*g\u0001h", "a_b_c_d_e_f_g_h")]
    public void ReplaceInvalidWindowsCharacters(string path, string expected)
    {
        Assert.Equal(expected, Internals.ArchiveExtractor.ReplaceInvalidWindowsCharacters(path));
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void ExtractToDirectory_DoesNotWriteAlternateDataStreams()
    {
        using var directory = new ExtractionDirectory();
        var existing = Path.Combine(directory.Path, "existing.txt");
        File.WriteAllText(existing, "existing");
        var data = CreateTar(TarFile("existing.txt:stream", "stream"), TarFile("dir/a?b.txt", "content"), TarHardLink("link.txt", "dir/a?b.txt"), TarSymbolicLink("symlink.txt", "dir/a?b.txt"));
        using var archive = ArchiveFile.Open(new MemoryStream(data));

        archive.ExtractToDirectory(directory.Path);

        Assert.False(File.Exists(existing + ":stream"));
        Assert.Equal("stream", File.ReadAllText(Path.Combine(directory.Path, "existing.txt_stream")));
        Assert.Equal("content", File.ReadAllText(Path.Combine(directory.Path, "dir", "a_b.txt")));
        Assert.Equal("content", File.ReadAllText(Path.Combine(directory.Path, "link.txt")));
        Assert.Equal("content", File.ReadAllText(Path.Combine(directory.Path, "symlink.txt")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExtractionOptions_Limits(bool async)
    {
        using var directory = new ExtractionDirectory();
        var data = CreateTar(TarDirectory("dir"), TarFile("dir/a.txt", new string('a', 300_000)), TarSymbolicLink("link", "dir"), TarFile("b.txt", "content"));

        await ExtractAsync(new ArchiveExtractionOptions { MaxEntryCount = 3 }, "count", succeeds: false);
        Assert.False(File.Exists(Path.Combine(directory.Path, "count", "b.txt")));
        Assert.True(File.Exists(Path.Combine(directory.Path, "count", "dir", "a.txt")));
        await ExtractAsync(new ArchiveExtractionOptions { MaxEntryCount = 4 }, "count4", succeeds: true);

        await ExtractAsync(new ArchiveExtractionOptions { MaxTotalSize = 299_999 }, "size", succeeds: false);
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(directory.Path, "size", "dir")));
        await ExtractAsync(new ArchiveExtractionOptions { MaxTotalSize = 300_006 }, "size6", succeeds: false);
        Assert.False(File.Exists(Path.Combine(directory.Path, "size6", "b.txt")));
        await ExtractAsync(new ArchiveExtractionOptions { MaxTotalSize = 300_007 }, "size7", succeeds: true);

        async Task ExtractAsync(ArchiveExtractionOptions options, string name, bool succeeds)
        {
            using var archive = ArchiveFile.Open(new MemoryStream(data));
            using var reader = ArchiveReader.Create(new MemoryStream(data));
            var destination = Path.Combine(directory.Path, name);
            var readerDestination = Path.Combine(directory.Path, name + "-reader");
            if (async && succeeds)
            {
                await archive.ExtractToDirectoryAsync(destination, options, TestContext.Current.CancellationToken);
                await reader.ExtractToDirectoryAsync(readerDestination, options, TestContext.Current.CancellationToken);
            }
            else if (async)
            {
                await Assert.ThrowsAsync<InvalidDataException>(() => archive.ExtractToDirectoryAsync(destination, options, TestContext.Current.CancellationToken));
                await Assert.ThrowsAsync<InvalidDataException>(() => reader.ExtractToDirectoryAsync(readerDestination, options, TestContext.Current.CancellationToken));
            }
            else if (succeeds)
            {
                archive.ExtractToDirectory(destination, options);
                reader.ExtractToDirectory(readerDestination, options);
            }
            else
            {
                Assert.Throws<InvalidDataException>(() => archive.ExtractToDirectory(destination, options));
                Assert.Throws<InvalidDataException>(() => reader.ExtractToDirectory(readerDestination, options));
            }

            Assert.Equal(GetNames(destination), GetNames(readerDestination));
        }

        static string[] GetNames(string path) => [.. Directory.GetFileSystemEntries(path, "*", SearchOption.AllDirectories).Select(entry => Path.GetRelativePath(path, entry)).Order(StringComparer.Ordinal)];
    }

    [Theory]
    [InlineData("file", "a/b/c/f", 3)]
    [InlineData("file", "f", 0)]
    [InlineData("file", "./a//./x/../b/f", 2)]
    [InlineData("directory", "a/b/c", 3)]
    [InlineData("directory", "a/b/c/", 3)]
    [InlineData("directory", "./a/x/../b/.", 2)]
    [InlineData("symbolic link", "a/b/link", 2)]
    [InlineData("hard link", "a/b/link", 2)]
    public async Task ExtractionOptions_MaxDirectoryDepth(string kind, string path, int depth)
    {
        // Creating a link needs a privilege on Windows
        global::Xunit.Assert.SkipWhen(OperatingSystem.IsWindows() && kind is "symbolic link", "The test process may not have the privilege");
        using var directory = new ExtractionDirectory();
        System.Formats.Tar.TarEntry entry = kind switch
        {
            "file" => TarFile(path, "content"),
            "directory" => TarDirectory(path),
            "symbolic link" => TarSymbolicLink(path, "target"),
            _ => TarHardLink(path, "first.txt"),
        };
        var data = CreateTar(TarFile("first.txt", "first"), entry, TarFile("last.txt", "last"));
        var index = 0;
        foreach (var useReader in new[] { false, true })
        {
            foreach (var useAsync in new[] { false, true })
            {
                var destination = Path.Combine(directory.Path, $"allowed{index}");
                await ExtractAsync(destination, depth, useReader, useAsync);
                Assert.True(File.Exists(Path.Combine(destination, "last.txt")));
                Assert.Equal(depth, GetDirectoryDepth(destination));

                if (depth > 0)
                {
                    // The entries before the refused one are extracted, and the refused one does not create any directory
                    destination = Path.Combine(directory.Path, $"refused{index}");
                    var exception = await Assert.ThrowsAsync<InvalidDataException>(() => ExtractAsync(destination, depth - 1, useReader, useAsync));
                    Assert.Contains($"{depth} nested directories", exception.Message, StringComparison.Ordinal);
                    Assert.Equal([Path.Combine(destination, "first.txt")], Directory.GetFileSystemEntries(destination));
                }

                index++;
            }
        }

        async Task ExtractAsync(string destination, int maxDepth, bool useReader, bool useAsync)
        {
            var options = new ArchiveExtractionOptions { MaxDirectoryDepth = maxDepth };
            using var archive = useReader ? null : ArchiveFile.Open(new MemoryStream(data));
            using var reader = useReader ? ArchiveReader.Create(new MemoryStream(data)) : null;
            if (useAsync)
            {
                await (archive?.ExtractToDirectoryAsync(destination, options, TestContext.Current.CancellationToken) ?? reader!.ExtractToDirectoryAsync(destination, options, TestContext.Current.CancellationToken));
            }
            else
            {
                archive?.ExtractToDirectory(destination, options);
                reader?.ExtractToDirectory(destination, options);
            }
        }
    }

    [Fact]
    public async Task ExtractionOptions_MaxDirectoryDepth_StaticMethods()
    {
        using var directory = new ExtractionDirectory();
        var zip = Path.Combine(directory.Path, "archive.zip");
        await using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            await using var stream = archive.CreateEntry("a/b/file.txt").Open();
            await stream.WriteAsync("content"u8.ToArray(), TestContext.Current.CancellationToken);
        }

        var sevenZip = Path.Combine(directory.Path, "archive.7z");
        await using (var archive = SevenZipFile.Open(sevenZip, SevenZipArchiveMode.Create))
        {
            await using var stream = archive.CreateEntry("a/b/file.txt").Open();
            await stream.WriteAsync("content"u8.ToArray(), TestContext.Current.CancellationToken);
        }

        // The entries of the RAR archive are renamed
        var rar = GetPath("Rar/generated-rar5-compressed.rar");
        var cancellationToken = TestContext.Current.CancellationToken;
        Func<string, ArchiveExtractionOptions, Task>[] extractions =
        [
            (destination, options) => Run(() => ArchiveFile.ExtractToDirectory(zip, destination, options)),
            (destination, options) => ArchiveFile.ExtractToDirectoryAsync(zip, destination, options, cancellationToken: cancellationToken),
            (destination, options) => Run(() => ZipFile.ExtractToDirectory(zip, destination, options)),
            (destination, options) => ZipFile.ExtractToDirectoryAsync(zip, destination, options, cancellationToken: cancellationToken),
            (destination, options) => Run(() => SevenZipFile.ExtractToDirectory(sevenZip, destination, options)),
            (destination, options) => SevenZipFile.ExtractToDirectoryAsync(sevenZip, destination, options, cancellationToken: cancellationToken),
            (destination, options) => Run(() => RarFile.ExtractToDirectory(rar, destination, options)),
            (destination, options) => RarFile.ExtractToDirectoryAsync(rar, destination, options, cancellationToken: cancellationToken),
        ];
        for (var i = 0; i < extractions.Length; i++)
        {
            foreach (var threads in new[] { 1, 4 })
            {
                var count = 0;
                Func<ArchiveEntry, string?> selector = _ => $"a/b/{Interlocked.Increment(ref count)}";
                var refused = Path.Combine(directory.Path, $"refused{i}-{threads}");
                await Assert.ThrowsAsync<InvalidDataException>(() => extractions[i](refused, new ArchiveExtractionOptions { MaxDirectoryDepth = 1, MaxDegreeOfParallelism = threads, EntryPathSelector = selector }));
                Assert.Empty(Directory.GetFileSystemEntries(refused));

                var allowed = Path.Combine(directory.Path, $"allowed{i}-{threads}");
                await extractions[i](allowed, new ArchiveExtractionOptions { MaxDirectoryDepth = 2, MaxDegreeOfParallelism = threads, EntryPathSelector = selector });
                Assert.Equal(2, GetDirectoryDepth(allowed));
            }
        }

        static Task Run(Action action)
        {
            action();
            return Task.CompletedTask;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExtractionOptions_MaxDirectoryDepth_Parallel(bool useAsync)
    {
        using var directory = new ExtractionDirectory();
        using var stream = new MemoryStream();
        await using (var archive = new SevenZipArchive(stream, SevenZipArchiveMode.Create, leaveOpen: true, readerOptions: null, new SevenZipCompressionOptions { Solid = false }))
        {
            for (var i = 0; i < 20; i++)
            {
                await using var content = archive.CreateEntry($"{i}/b/file.txt").Open();
                await content.WriteAsync("content"u8.ToArray(), TestContext.Current.CancellationToken);
            }
        }

        await ExtractAsync("allowed", 2);
        Assert.HasCount(20, Directory.GetFiles(Path.Combine(directory.Path, "allowed"), "*", SearchOption.AllDirectories));
        await Assert.ThrowsAsync<InvalidDataException>(() => ExtractAsync("refused", 1));
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(directory.Path, "refused")));

        async Task ExtractAsync(string name, int maxDepth)
        {
            stream.Position = 0;
            using var archive = ArchiveFile.Open(stream, leaveOpen: true);
            var options = new ArchiveExtractionOptions { MaxDirectoryDepth = maxDepth, MaxDegreeOfParallelism = 4 };
            if (useAsync)
            {
                await archive.ExtractToDirectoryAsync(Path.Combine(directory.Path, name), options, TestContext.Current.CancellationToken);
            }
            else
            {
                archive.ExtractToDirectory(Path.Combine(directory.Path, name), options);
            }
        }
    }

    [Theory]
    [InlineData(1001)]
    [InlineData(16_000)]
    public async Task ExtractToDirectory_DefaultMaxDirectoryDepth(int depth)
    {
        // The limit is checked before the system refuses the length of the path
        using var directory = new ExtractionDirectory();
        var data = CreateTar(new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.RegularFile, string.Concat(Enumerable.Repeat("a/", depth)) + "f"));
        using var archive = ArchiveFile.Open(new MemoryStream(data));
        Assert.Throws<InvalidDataException>(() => archive.ExtractToDirectory(directory.Path));
        await Assert.ThrowsAsync<InvalidDataException>(() => archive.ExtractToDirectoryAsync(directory.Path, cancellationToken: TestContext.Current.CancellationToken));

        using var reader = ArchiveReader.Create(new MemoryStream(data));
        Assert.True(reader.MoveToNextEntry());
        Assert.Throws<InvalidDataException>(() => reader.WriteEntryToDirectory(directory.Path));
        await Assert.ThrowsAsync<InvalidDataException>(() => reader.WriteEntryToDirectoryAsync(directory.Path, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Empty(Directory.GetFileSystemEntries(directory.Path));
    }

    /// <summary>Gets the number of nested directories under a directory.</summary>
    private static int GetDirectoryDepth(string path)
    {
        return new DirectoryInfo(path).EnumerateDirectories("*", SearchOption.AllDirectories)
            .Select(child => Path.GetRelativePath(path, child.FullName).Count(c => c == Path.DirectorySeparatorChar) + 1)
            .DefaultIfEmpty(0)
            .Max();
    }

    [Fact]
    public void ArchiveExtractor_ExtractFileFromSeveralThreads()
    {
        using var directory = new ExtractionDirectory();
        var entries = Enumerable.Range(0, 200).Select(i => TarFile($"dir{i % 7}/sub/{i}.txt", new string((char)('a' + (i % 26)), i * 1000))).ToArray();
        using var archive = ArchiveFile.Open(new MemoryStream(CreateTar(entries)));
        var totalSize = archive.Entries.Sum(entry => entry.Length);
        var selectorCalls = 0;
        Extract("out", totalSize);
        foreach (var entry in archive.Entries)
        {
            Assert.Equal(new string((char)('a' + (int.Parse(Path.GetFileNameWithoutExtension(entry.Name), System.Globalization.CultureInfo.InvariantCulture) % 26)), (int)entry.Length), File.ReadAllText(Path.Combine(directory.Path, "out", entry.FullName)));
        }

        Assert.Equal(200, selectorCalls);
        Assert.Throws<AggregateException>(() => Extract("limited", totalSize - 1));
        var files = Directory.GetFiles(Path.Combine(directory.Path, "limited"), "*", SearchOption.AllDirectories);
        Assert.DoesNotContain(files, file => file.EndsWith(".tmp", StringComparison.Ordinal));
        Assert.True(files.Sum(file => new FileInfo(file).Length) < totalSize);

        void Extract(string name, long maxTotalSize)
        {
            var options = new ArchiveExtractionOptions
            {
                MaxTotalSize = maxTotalSize,
                MaxEntryCount = 200,
                EntryPathSelector = entry =>
                {
                    selectorCalls++;
                    return entry.FullName;
                },
            };
            var extractor = new Internals.ArchiveExtractor(Path.Combine(directory.Path, name), options, ArchiveFormat.SevenZip);
            var contents = archive.Entries.Select(entry => (Entry: entry, Content: new string((char)('a' + (int.Parse(Path.GetFileNameWithoutExtension(entry.Name), System.Globalization.CultureInfo.InvariantCulture) % 26)), (int)entry.Length))).ToArray();
            Parallel.ForEach(contents, item => extractor.ExtractFile(item.Entry, () => new MemoryStream(Encoding.UTF8.GetBytes(item.Content)), TestContext.Current.CancellationToken));
            extractor.Complete();
        }
    }

    [Fact]
    public void ExtractionOptions_Validation()
    {
        var options = new ArchiveExtractionOptions();
        Assert.False(options.OverwriteFiles);
        Assert.Equal(int.MaxValue, options.MaxEntryCount);
        Assert.Equal(long.MaxValue, options.MaxTotalSize);
        Assert.Equal(1000, options.MaxDirectoryDepth);
        Assert.Equal(1, options.MaxDegreeOfParallelism);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.MaxEntryCount = -1);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.MaxTotalSize = -1);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.MaxDirectoryDepth = -1);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.MaxDegreeOfParallelism = 0);
    }

    [Fact]
    public void ExtractionOptions_EntryPathSelector()
    {
        using var directory = new ExtractionDirectory();
        var data = CreateTar(TarDirectory("root"), TarFile("root/a.txt", "a"), TarFile("root/b.log", "b"), TarHardLink("root/c.txt", "root/a.txt"), TarFile("../evil.txt", "evil"));
        using var archive = ArchiveFile.Open(new MemoryStream(data));
        var options = new ArchiveExtractionOptions
        {
            // The skipped entry is not counted. The path of an entry whose name leaves the directory can be replaced.
            MaxEntryCount = 4,
            EntryPathSelector = entry => entry.FullName switch
            {
                "../evil.txt" => "safe.txt",
                var name when name.EndsWith(".log", StringComparison.Ordinal) => null,
                var name => name["root".Length..].TrimStart('/'),
            },
        };

        archive.ExtractToDirectory(directory.Path, options);

        Assert.Equal(["a.txt", "c.txt", "safe.txt"], Directory.GetFileSystemEntries(directory.Path).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        File.WriteAllText(Path.Combine(directory.Path, "a.txt"), "changed");
        Assert.Equal("changed", File.ReadAllText(Path.Combine(directory.Path, "c.txt")));
    }

    [Theory]
    [InlineData("../evil.txt")]
    [InlineData("/evil.txt")]
    [InlineData("link/evil.txt")]
    [InlineData("a\0b")]
    public void ExtractionOptions_EntryPathSelector_RejectsPathsOutsideOfTheDirectory(string path)
    {
        using var directory = new ExtractionDirectory();
        var destination = Path.Combine(directory.Path, "out");
        using var archive = ArchiveFile.Open(new MemoryStream(CreateTar(TarSymbolicLink("link", "."), TarFile("file.txt", "content"))));
        var options = new ArchiveExtractionOptions { EntryPathSelector = entry => entry.LinkTarget is null ? path : entry.FullName };

        Assert.Throws<IOException>(() => archive.ExtractToDirectory(destination, options));

        Assert.Equal([Path.Combine(destination, "link")], Directory.GetFileSystemEntries(destination));
        Assert.Equal([destination], Directory.GetFileSystemEntries(directory.Path));
    }

    [Fact]
    public void ExtractionOptions_EntryPathSelector_TheTargetOfAHardLinkIsSkipped()
    {
        using var directory = new ExtractionDirectory();
        File.WriteAllText(Path.Combine(directory.Path, "file.txt"), "existing");
        using var archive = ArchiveFile.Open(new MemoryStream(CreateTar(TarFile("file.txt", "content"), TarHardLink("link.txt", "file.txt"))));
        var options = new ArchiveExtractionOptions { EntryPathSelector = entry => entry.HardLinkTarget is null ? null : entry.FullName };

        Assert.Throws<IOException>(() => archive.ExtractToDirectory(directory.Path, options));
        Assert.HasCount(1, Directory.GetFileSystemEntries(directory.Path));
    }

    [Fact]
    public async Task ExtractionOptions_StaticMethods()
    {
        using var directory = new ExtractionDirectory();
        string[] archives = ["Archive/sample.tar.gz", "Zip/deflate.zip", "SevenZip/lzma2.7z", "Rar/generated-rar5-compressed.rar"];
        foreach (var name in archives)
        {
            var path = GetPath(name);
            var options = new ArchiveExtractionOptions { MaxEntryCount = 0 };
            Assert.Throws<InvalidDataException>(() => ArchiveFile.ExtractToDirectory(path, directory.Path, options));
            await Assert.ThrowsAsync<InvalidDataException>(() => ArchiveFile.ExtractToDirectoryAsync(path, directory.Path, options, cancellationToken: TestContext.Current.CancellationToken));
        }

        var none = new ArchiveExtractionOptions { EntryPathSelector = _ => null };
        ZipFile.ExtractToDirectory(GetPath(archives[1]), directory.Path, none);
        await ZipFile.ExtractToDirectoryAsync(GetPath(archives[1]), directory.Path, none, cancellationToken: TestContext.Current.CancellationToken);
        SevenZipFile.ExtractToDirectory(GetPath(archives[2]), directory.Path, none);
        await SevenZipFile.ExtractToDirectoryAsync(GetPath(archives[2]), directory.Path, none, cancellationToken: TestContext.Current.CancellationToken);
        RarFile.ExtractToDirectory(GetPath(archives[3]), directory.Path, none);
        await RarFile.ExtractToDirectoryAsync(GetPath(archives[3]), directory.Path, none, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Empty(Directory.GetFileSystemEntries(directory.Path));
    }

    [Fact]
    public void ExtractToFile_WritesToTheTargetOfALink()
    {
        using var directory = new ExtractionDirectory();
        var target = Path.Combine(directory.Path, "target.txt");
        var link = Path.Combine(directory.Path, "link.txt");
        File.CreateSymbolicLink(link, "target.txt");
        using var archive = ArchiveFile.Open(GetPath("Archive/sample.tar"));
        var entry = archive.GetEntry("hello.txt")!;

        Assert.Throws<IOException>(() => entry.ExtractToFile(link));
        entry.ExtractToFile(link, overwrite: true);
        Assert.Equal("Hello, archive!\n", File.ReadAllText(target));
        entry.ExtractToFile(link, overwrite: true);

        Assert.Equal("target.txt", new FileInfo(link).LinkTarget);
        Assert.HasCount(2, Directory.GetFileSystemEntries(directory.Path));
    }

    [Fact, RunIf(TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public async Task ExtractToFile_Device()
    {
        var mode = File.GetUnixFileMode("/dev/null");
        using var archive = ArchiveFile.Open(GetPath("Archive/sample.tar"));
        var entry = archive.GetEntry("hello.txt")!;

        entry.ExtractToFile("/dev/null", overwrite: true);
        await entry.ExtractToFileAsync("/dev/null", overwrite: true, TestContext.Current.CancellationToken);

        Assert.Equal(mode, File.GetUnixFileMode("/dev/null"));
        Assert.Equal(0, new FileInfo("/dev/null").Length);
    }

    [Fact]
    public void Documentation_ExtractionOptions()
    {
        using var directory = new ExtractionDirectory();
        var path = GetPath("Archive/sample.tar.gz");
        var destination = directory.Path;

        #region ArchiveExtractionOptions_Limits
        var options = new ArchiveExtractionOptions
        {
            OverwriteFiles = true,

            // An archive that has more entries, more content, or more nested directories, throws an InvalidDataException
            MaxEntryCount = 10_000,
            MaxTotalSize = 1024 * 1024 * 1024,
            MaxDirectoryDepth = 100,

            // Extracts the text files only
            EntryPathSelector = entry => entry.FullName.EndsWith(".txt", StringComparison.Ordinal) ? entry.FullName : null,
        };

        ArchiveFile.ExtractToDirectory(path, destination, options);
        #endregion

        Assert.True(File.Exists(Path.Combine(destination, "hello.txt")));
        Assert.Null(new FileInfo(Path.Combine(destination, "link-to-hello")).LinkTarget);
    }

    private static byte[] CreateTar(params System.Formats.Tar.TarEntry[] entries)
    {
        using var stream = new MemoryStream();
        using (var writer = new System.Formats.Tar.TarWriter(stream, leaveOpen: true))
        {
            foreach (var entry in entries)
            {
                writer.WriteEntry(entry);
            }
        }

        return stream.ToArray();
    }

    private static System.Formats.Tar.UstarTarEntry TarFile(string name, string content, string mode = "rw-r--r--")
    {
        return new(System.Formats.Tar.TarEntryType.RegularFile, name) { DataStream = new MemoryStream(Encoding.UTF8.GetBytes(content)), Mode = ParseMode(mode) };
    }

    private static System.Formats.Tar.UstarTarEntry TarDirectory(string name, string mode = "rwxr-xr-x", DateTimeOffset? time = null)
    {
        return new(System.Formats.Tar.TarEntryType.Directory, name) { Mode = ParseMode(mode), ModificationTime = time ?? DateTimeOffset.UnixEpoch };
    }

    private static System.Formats.Tar.UstarTarEntry TarSymbolicLink(string name, string target) => new(System.Formats.Tar.TarEntryType.SymbolicLink, name) { LinkName = target };

    private static System.Formats.Tar.UstarTarEntry TarHardLink(string name, string target) => new(System.Formats.Tar.TarEntryType.HardLink, name) { LinkName = target };

    /// <summary>Replaces the target of the link that ends a tar archive by one that <see cref="System.Formats.Tar.TarWriter"/> may not accept.</summary>
    private static void SetTargetOfLastLink(byte[] tar, string target)
    {
        // The two empty blocks of the end of the archive follow the header
        var header = tar.AsSpan(tar.Length - (3 * 512), 512);
        var linkName = header.Slice(157, 100);
        linkName.Clear();
        Encoding.UTF8.GetBytes(target, linkName);
        var checksum = header.Slice(148, 8);
        checksum.Fill((byte)' ');
        var sum = 0;
        foreach (var value in header)
        {
            sum += value;
        }

        Encoding.UTF8.GetBytes(Convert.ToString(sum, 8).PadLeft(6, '0') + "\0 ", checksum);
    }

    private static UnixFileMode ParseMode(string mode)
    {
        var result = 0;
        foreach (var c in mode)
        {
            result = (result << 1) | (c is '-' ? 0 : 1);
        }

        return (UnixFileMode)result;
    }

    private static string FormatMode(UnixFileMode mode)
    {
        return string.Create(9, (int)mode, static (span, mode) =>
        {
            for (var i = 0; i < span.Length; i++)
            {
                span[i] = (mode & (0x100 >> i)) is 0 ? '-' : "rwx"[i % 3];
            }
        });
    }

    /// <summary>Creates a zip archive whose only entry, <c>file.bin</c>, does not have the content that its CRC-32 tells.</summary>
    private static byte[] CreateCorruptedZip(int length)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true, readerOptions: null, new ZipCompressionOptions { CompressionMethod = ZipCompressionMethod.Stored }))
        {
            using var content = archive.CreateEntry("file.bin").Open();
            content.Write(Enumerable.Repeat((byte)'a', length).ToArray());
        }

        // A byte at the end of the content
        var data = stream.ToArray();
        data[data.AsSpan().LastIndexOf("aaaaaaaaaa"u8) + 5]++;
        return data;
    }

    /// <summary>A directory whose content can be deleted whatever its permissions are.</summary>
    private sealed class ExtractionDirectory : IDisposable
    {
        public ExtractionDirectory()
        {
            // The temporary directory of macOS is under a link, /var
            var path = Directory.CreateTempSubdirectory().FullName;
            Path = OperatingSystem.IsMacOS() && path.StartsWith("/var/", StringComparison.Ordinal) ? "/private" + path : path;
        }

        public string Path { get; }

        public void Dispose()
        {
            if (!OperatingSystem.IsWindows())
            {
                MakeWritable(new DirectoryInfo(Path));
            }

            Directory.Delete(Path, recursive: true);
        }

        [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
        private static void MakeWritable(DirectoryInfo directory)
        {
            directory.UnixFileMode |= UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            foreach (var child in directory.EnumerateDirectories())
            {
                if (child.LinkTarget is null)
                {
                    MakeWritable(child);
                }
            }
        }
    }

    /// <summary>A stream that calls a method once, when it is read past a position.</summary>
    private sealed class CallbackStream(byte[] data, long position, Action callback) : MemoryStream(data)
    {
        private Action? _callback = callback;

        public override bool CanSeek => false;

        public override int Read(byte[] buffer, int offset, int count)
        {
            var result = base.Read(buffer, offset, Math.Min(count, 4096));
            if (Position > position && _callback is { } callback)
            {
                _callback = null;
                callback();
            }

            return result;
        }

        public override int Read(Span<byte> buffer)
        {
            var array = new byte[Math.Min(buffer.Length, 4096)];
            var result = Read(array, 0, array.Length);
            array.AsSpan(0, result).CopyTo(buffer);
            return result;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new(Read(buffer.Span));
        }
    }

    [Fact]
    public void MaxMemoryUsage_AppliesToTheDecompressionOfTheTarArchive()
    {
        // xz -6 uses an 8 MiB dictionary, and the block declares the size of its data, which is smaller
        var options = new ArchiveReaderOptions { MaxMemoryUsage = 4096 };
        Assert.Throws<InvalidDataException>(() => ArchiveFile.Open(GetPath("Archive/sample.tar.xz"), options));
        Assert.Throws<InvalidDataException>(() =>
        {
            using var reader = ArchiveReader.Create(GetPath("Archive/sample.tar.xz"), options);
        });

        using var archive = ArchiveFile.Open(GetPath("Archive/sample.tar.xz"), new ArchiveReaderOptions { MaxMemoryUsage = 16 * 1024 * 1024 });
        Assert.HasCount(6, archive.Entries);
    }

    [Theory]
    [InlineData("Archive/sample.tar", 6)]
    [InlineData("Archive/sample.tar.gz", 6)]
    [InlineData("Zip/deflate.zip", 0)]
    [InlineData("Rar/generated-rar5-compressed.rar", 0)]
    public async Task MaxEntryCount_Reader(string name, int entryCount)
    {
        if (entryCount is 0)
        {
            using var archive = ArchiveFile.Open(GetPath(name));
            entryCount = archive.Entries.Count;
        }

        using (var reader = ArchiveReader.Create(GetPath(name), new ArchiveReaderOptions { MaxEntryCount = entryCount }))
        {
            for (var i = 0; i < entryCount; i++)
            {
                Assert.True(reader.MoveToNextEntry());
            }

            Assert.False(reader.MoveToNextEntry());
        }

        var options = new ArchiveReaderOptions { MaxEntryCount = entryCount - 1 };
        using var limitedReader = ArchiveReader.Create(GetPath(name), options);
        await using var asyncReader = await ArchiveReader.CreateAsync(GetPath(name), options, TestContext.Current.CancellationToken);
        for (var i = 0; i < entryCount - 1; i++)
        {
            Assert.True(limitedReader.MoveToNextEntry());
            Assert.True(await asyncReader.MoveToNextEntryAsync(TestContext.Current.CancellationToken));
        }

        // The entry that exceeds the limit is not available, and the next calls throw too
        for (var i = 0; i < 2; i++)
        {
            Assert.Throws<InvalidDataException>(() => limitedReader.MoveToNextEntry());
            Assert.Null(limitedReader.Entry);
            await Assert.ThrowsAsync<InvalidDataException>(async () => await asyncReader.MoveToNextEntryAsync(TestContext.Current.CancellationToken));
            Assert.Null(asyncReader.Entry);
        }
    }

    [Theory]
    [InlineData("Archive/sample.tar")]
    [InlineData("Archive/sample.tar.gz")]
    public void MaxEntryCount_Open_Tar(string name)
    {
        using var archive = ArchiveFile.Open(GetPath(name), new ArchiveReaderOptions { MaxEntryCount = 6 });
        Assert.HasCount(6, archive.Entries);
        Assert.Throws<InvalidDataException>(() => ArchiveFile.Open(GetPath(name), new ArchiveReaderOptions { MaxEntryCount = 5 }));
    }

    [Fact]
    public void MaxTemporaryFileSize_LimitsTheDecompressionOfTheTarArchive()
    {
        var length = new FileInfo(GetPath("Archive/sample.tar")).Length;
        using var archive = ArchiveFile.Open(GetPath("Archive/sample.tar.gz"), new ArchiveReaderOptions { MaxTemporaryFileSize = length });
        Assert.HasCount(6, archive.Entries);
        Assert.Throws<InvalidDataException>(() => ArchiveFile.Open(GetPath("Archive/sample.tar.gz"), new ArchiveReaderOptions { MaxTemporaryFileSize = length - 1 }));

        // No temporary file
        using var tar = ArchiveFile.Open(GetPath("Archive/sample.tar"), new ArchiveReaderOptions { MaxTemporaryFileSize = 0 });
        Assert.HasCount(6, tar.Entries);
    }

    [Fact]
    public void Documentation_Examples()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "sample.tar.gz");
            File.Copy(GetPath("Archive/sample.tar.gz"), path);
            var destination = Path.Combine(directory.FullName, "extracted");

            #region ArchiveFile_Open
            // The format is detected from the content: zip, 7z, RAR, or tar compressed with gzip, bzip2, XZ, ...
            using (var archive = ArchiveFile.Open(path))
            {
                foreach (var entry in archive.Entries)
                {
                    if (entry.IsDirectory)
                        continue;

                    using var stream = entry.Open();
                    using var reader = new StreamReader(stream);
                    var text = reader.ReadToEnd();
                    Assert.NotNull(text);
                }

                var hello = archive.GetEntry("hello.txt");
                Assert.Equal(16, hello?.Length);
            }

            ArchiveFile.ExtractToDirectory(path, destination);
            #endregion

            Assert.True(File.Exists(Path.Combine(destination, "docs", "lines.txt")));

            #region ArchiveReader_ForwardOnly
            // The stream does not need to be seekable: a network response, a pipe, ...
            using var input = File.OpenRead(path);
            using var archiveReader = ArchiveReader.Create(input);
            Assert.Equal(ArchiveFormat.Tar, archiveReader.Format);
            Assert.Equal(CompressionFormat.GZip, archiveReader.CompressionFormat);
            while (archiveReader.MoveToNextEntry())
            {
                var entry = archiveReader.Entry!;
                if (entry.FullName.EndsWith(".txt", StringComparison.Ordinal))
                {
                    // The content can be read until the reader moves to the next entry
                    using var content = archiveReader.OpenEntryStream();
                    using var copy = new MemoryStream();
                    content.CopyTo(copy);
                    Assert.Equal(entry.Length, copy.Length);
                }
            }
            #endregion
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Documentation_Pipe()
    {
        #region ArchiveReader_Pipe
        // A pipe is not seekable, like the body of an HTTP request or the standard output of a process
        using var output = new AnonymousPipeServerStream(PipeDirection.Out);
        using var input = new AnonymousPipeClientStream(PipeDirection.In, output.ClientSafePipeHandle);
        var writer = Task.Run(() =>
        {
            // Each entry is compressed into the pipe as it is written
            using var archive = new ZipArchive(output, ZipArchiveMode.Create);
            foreach (var name in new[] { "a.txt", "b.txt" })
            {
                using var stream = new StreamWriter(archive.CreateEntry(name).Open());
                stream.Write($"Content of {name}");
            }
        });

        // The entries are read while the archive is being written
        using var reader = ArchiveReader.Create(input);
        var contents = new Dictionary<string, string>(StringComparer.Ordinal);
        while (reader.MoveToNextEntry())
        {
            using var content = new StreamReader(reader.OpenEntryStream());
            contents[reader.Entry!.FullName] = content.ReadToEnd();
        }

        await writer;
        Assert.Equal("Content of b.txt", contents["b.txt"]);
        #endregion
        Assert.HasCount(2, contents);
    }

    [Fact]
    public async Task Documentation_OpenAsync()
    {
        var names = new List<string>();
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var stream = new ScriptedReadStream(await File.ReadAllBytesAsync(GetPath("Archive/sample.tar.gz"), cancellationToken)) { Seekable = true, AsyncOnly = true };

        #region ArchiveFile_OpenAsync
        // The stream is seekable, but it may refuse synchronous reads
        await using var archive = await ArchiveFile.OpenAsync(stream, cancellationToken: cancellationToken);
        foreach (var entry in archive.Entries.Where(entry => !entry.IsDirectory))
        {
            await using var content = await entry.OpenAsync(cancellationToken);
            using var copy = new MemoryStream();
            await content.CopyToAsync(copy, cancellationToken);
            names.Add(entry.FullName);
        }
        #endregion

        Assert.Equal(["hello.txt", "docs/lines.txt", "docs/sub/nested.txt", "link-to-hello"], names);
    }

    [Fact]
    public async Task Documentation_Async()
    {
        var names = new List<string>();
        await using var stream = ZipTestData.CreateAsyncOnlyStream(await File.ReadAllBytesAsync(GetPath("Archive/sample.tar.gz"), TestContext.Current.CancellationToken), 4096);
        var cancellationToken = TestContext.Current.CancellationToken;

        #region ArchiveReader_Async
        // The stream may refuse synchronous reads, as the body of an ASP.NET Core request does
        await using var reader = await ArchiveReader.CreateAsync(stream, cancellationToken: cancellationToken);
        while (await reader.MoveToNextEntryAsync(cancellationToken))
        {
            var entry = reader.Entry!;
            if (entry.IsDirectory)
                continue;

            await using var content = await entry.OpenAsync(cancellationToken);
            using var copy = new MemoryStream();
            await content.CopyToAsync(copy, cancellationToken);
            names.Add(entry.FullName);
        }
        #endregion

        Assert.Equal(["hello.txt", "docs/lines.txt", "docs/sub/nested.txt", "link-to-hello"], names);
    }

    private static void AssertSample(IReadOnlyList<ArchiveEntry> entries, bool readTwice)
    {
        AssertSampleEntries(entries);
        foreach (var name in SampleFiles)
        {
            var entry = entries.Single(e => e.FullName == name);
            var first = Read(entry);
            Assert.Equal(entry.Length, first.Length);
            if (readTwice)
            {
                Assert.Equal(first, Read(entry));
            }
        }

        Assert.Equal("Hello, archive!\n"u8.ToArray(), Read(entries.Single(e => e.FullName == "hello.txt")));
    }

    private static void AssertSampleEntries(IReadOnlyList<ArchiveEntry> entries)
    {
        Assert.Equal(["hello.txt", "docs/", "docs/lines.txt", "docs/sub/", "docs/sub/nested.txt", "link-to-hello"], entries.Select(e => e.FullName));
        Assert.True(entries[1].IsDirectory);
        Assert.Equal("hello.txt", entries[5].LinkTarget);
        Assert.Equal(21490, entries[2].Length);
        Assert.Equal(new DateTimeOffset(2024, 1, 2, 8, 4, 5, TimeSpan.Zero), entries[0].LastWriteTime);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead, entries[0].UnixFileMode);
    }

    private static byte[] Read(ArchiveEntry entry)
    {
        using var stream = entry.Open();
        return ReadAll(stream);
    }

    private static string Hash(ArchiveEntry entry) => Convert.ToHexString(SHA256.HashData(Read(entry)));

    private static byte[] CompressGZip(byte[] data)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            gzip.Write(data);
        }

        return output.ToArray();
    }

    /// <summary>Sets the size field of the first header of a tar archive, and updates its checksum.</summary>
    private static void SetTarSize(byte[] data, ReadOnlySpan<byte> size)
    {
        size.CopyTo(data.AsSpan(124));
        UpdateTarChecksum(data);
    }

    /// <summary>Updates the checksum of the first header of a tar archive.</summary>
    private static void UpdateTarChecksum(byte[] data)
    {
        "        "u8.CopyTo(data.AsSpan(148));
        var checksum = 0;
        foreach (var value in data.AsSpan(0, 512))
        {
            checksum += value;
        }

        System.Text.Encoding.ASCII.GetBytes(Convert.ToString(checksum, 8).PadLeft(6, '0') + "\0 ").CopyTo(data, 148);
    }

    private static byte[] ReadAll(Stream stream)
    {
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }
}
