using System.IO.Compression;
using System.Security.Cryptography;

namespace Meziantou.Framework.Compression.Tests;

/// <summary>The zip fixtures of TestData/Zip (see TestData/Zip/README.md) and the SHA-256 of their content.</summary>
internal static class ZipTestData
{
    private static readonly string[] StandardFiles = ["hello.txt", "lorem.txt", "random.bin", "empty.txt", "dir/nested.txt"];
    private static readonly string[] StreamedFiles = ["hello.txt", "lorem.txt", "random.bin", "dir/nested.txt"];

    private static readonly Dictionary<string, string> Hashes = new(StringComparer.Ordinal)
    {
        ["hello.txt"] = "d9014c4624844aa5bac314773d6b689ad467fa4e1d1a50a1b8a99d5a95f72ff5",
        ["lorem.txt"] = "3112cd5e8cf19288a5768ecb327b2727aa625305eb205185fd82ecf63cec61b6",
        ["random.bin"] = "0486250ade8703729acb211a2fe288ceec6450be9d301cf3daf76469156d7c6e",
        ["empty.txt"] = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855",
        ["dir/nested.txt"] = "6c201a9a8f6dd6dc13010b1a1da3b7772a4d79f38df1972d8ef21675827b9346",
        ["big.bin"] = "d60cb5854818174a1c79844293a6e82bd56aa49a129ebc81dd9343ce65d1b033",
        ["tricky.bin"] = "54a9c6e1406ebd4df19723ff14d91a015add79ee830391685a7a5ea4558e28d4",

        // The content of the stdin entry of Info-ZIP is lorem.txt, and the other names have the content of hello.txt or lorem.txt
        ["-"] = "3112cd5e8cf19288a5768ecb327b2727aa625305eb205185fd82ecf63cec61b6",
        ["café/日本.txt"] = "d9014c4624844aa5bac314773d6b689ad467fa4e1d1a50a1b8a99d5a95f72ff5",
        ["naïve.txt"] = "3112cd5e8cf19288a5768ecb327b2727aa625305eb205185fd82ecf63cec61b6",
        ["résumé/café.txt"] = "d9014c4624844aa5bac314773d6b689ad467fa4e1d1a50a1b8a99d5a95f72ff5",
        ["日本語.txt"] = "d9014c4624844aa5bac314773d6b689ad467fa4e1d1a50a1b8a99d5a95f72ff5",
        ["link"] = Convert.ToHexStringLower(SHA256.HashData("hello.txt"u8)),
        ["ntfs.txt"] = Convert.ToHexStringLower(SHA256.HashData("ntfs"u8)),
        ["unix.txt"] = Convert.ToHexStringLower(SHA256.HashData("unix"u8)),
        ["dos.txt"] = Convert.ToHexStringLower(SHA256.HashData("dos"u8)),
    };

    /// <summary>The archives, their password, and the files they contain.</summary>
    public static TheoryData<string, string?, string[]> Fixtures => new()
    {
        { "stored.zip", null, StandardFiles },
        { "deflate.zip", null, StandardFiles },
        { "deflate64.zip", null, StandardFiles },
        { "bzip2.zip", null, StandardFiles },
        { "lzma.zip", null, StandardFiles },
        { "lzma-eos-python.zip", null, StandardFiles },
        { "ppmd.zip", null, StandardFiles },
        { "xz.zip", null, StandardFiles },
        { "zstd.zip", null, StandardFiles },
        { "zipcrypto.zip", "password", StandardFiles },
        { "zipcrypto-infozip.zip", "password", StandardFiles },
        { "zipcrypto-bsdtar.zip", "password", StandardFiles },
        { "aes128.zip", "password", StandardFiles },
        { "aes192.zip", "password", StandardFiles },
        { "aes256.zip", "password", StandardFiles },
        { "aes256-stored.zip", "password", ["hello.txt", "lorem.txt"] },
        { "aes-bsdtar.zip", "password", StandardFiles },
        { "bsdtar.zip", null, StandardFiles },
        { "streamed-infozip.zip", null, StreamedFiles },
        { "stdin-infozip.zip", null, ["-"] },
        { "descriptor-python.zip", null, StandardFiles },
        { "descriptor-zip64-python.zip", null, StandardFiles },
        { "descriptor-stored.zip", null, [.. StandardFiles, "tricky.bin"] },
        { "descriptor-stored-zip64.zip", null, StandardFiles },
        { "descriptor-deflate-nosig.zip", null, StandardFiles },
        { "zip64-python.zip", null, StandardFiles },
        { "zip64-eocd.zip", null, StandardFiles },
        { "sfx.zip", null, StandardFiles },
        { "comments.zip", null, ["hello.txt"] },
        { "utf8-names.zip", null, ["café/日本.txt", "naïve.txt"] },
        { "cp437-names.zip", null, ["résumé/café.txt", "日本語.txt"] },
        { "symlink.zip", null, ["hello.txt", "link"] },
        { "timestamps.zip", null, ["ntfs.txt", "unix.txt", "dos.txt"] },
        { "empty.zip", null, [] },
    };

    /// <summary>The archives that <see cref="System.IO.Compression.ZipArchive"/> reads too.</summary>
    public static TheoryData<string, string?> BclFixtures
    {
        get
        {
            var data = new TheoryData<string, string?>
            {
                { "stored.zip", null },
                { "deflate.zip", null },
                { "deflate64.zip", null },
                { "bsdtar.zip", null },
                { "streamed-infozip.zip", null },
                { "descriptor-python.zip", null },
                { "descriptor-zip64-python.zip", null },
                { "descriptor-stored.zip", null },
                { "descriptor-deflate-nosig.zip", null },
                { "zip64-python.zip", null },
                { "zip64-eocd.zip", null },
                { "comments.zip", null },
                { "utf8-names.zip", null },
                { "symlink.zip", null },
            };
#if NET11_0_OR_GREATER
            data.Add("zipcrypto.zip", "password");
            data.Add("aes128.zip", "password");
            data.Add("aes192.zip", "password");
            data.Add("aes256.zip", "password");
            data.Add("aes256-stored.zip", "password");
#endif
            return data;
        }
    }

    public static string GetPath(string fileName) => Path.Combine(AppContext.BaseDirectory, "TestData", "Zip", fileName);

    public static string GetLegacyPath(string fileName) => Path.Combine(AppContext.BaseDirectory, "TestData", "ZipLegacy", fileName);

    public static Stream OpenRead(string fileName) => File.OpenRead(GetPath(fileName));

    public static AsyncOnlyStream OpenReadAsyncOnly(string fileName, bool seekable, int maxRead = 0) => new(new MemoryStream(ReadBytes(fileName)), seekable, maxRead);

    public static byte[] ReadBytes(string fileName) => File.ReadAllBytes(GetPath(fileName));

    public static string GetExpectedHash(string name) => Hashes.TryGetValue(name, out var hash) ? hash : throw new InvalidOperationException("Unexpected entry: " + name);

    public static string Hash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    public static byte[] ReadAll(Stream stream)
    {
        using (stream)
        {
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            return copy.ToArray();
        }
    }

    /// <summary>Creates a read-only stream that cannot seek, like a network stream, whose reads return at most <paramref name="maxRead"/> bytes.</summary>
    public static RestrictedStream CreateForwardOnlyStream(byte[] data, int maxRead) => CreateForwardOnlyStream(new MemoryStream(data, writable: false), maxRead);

    /// <summary>
    /// Creates a read-only stream that cannot seek over <paramref name="stream"/>, whose reads return at most
    /// <paramref name="maxRead"/> bytes (0: no limit). Disposing it disposes <paramref name="stream"/>.
    /// </summary>
    public static RestrictedStream CreateForwardOnlyStream(Stream stream, int maxRead)
    {
        return new RestrictedStream(stream, new RestrictedStreamOptions
        {
            AllowReading = true,
            AllowSynchronousCalls = true,
            AllowAsynchronousCalls = true,
            MaxReadLength = maxRead,
        });
    }

    /// <summary>Creates a write-only stream that cannot seek, like a pipe. Disposing it disposes <paramref name="output"/>.</summary>
    public static RestrictedStream CreateNonSeekableWriteStream(Stream output)
    {
        return new RestrictedStream(output, new RestrictedStreamOptions
        {
            AllowWriting = true,
            AllowSynchronousCalls = true,
            AllowAsynchronousCalls = true,
        });
    }

    /// <summary>
    /// Creates a small zip archive (an entry "nested.txt") that ends with its zip64 records, without an end of central
    /// directory record, to store at a position of another archive: at the end of the comment or of an extra field of its last
    /// entry. Every byte is less than 0x80, so that it can be a comment.
    /// </summary>
    public static byte[] CreateNestedZip64Archive(long position)
    {
        var name = "nested.txt"u8;
        var content = Enumerable.Range(0, 1000).Select(i => Encoding.ASCII.GetBytes("nested " + i)).First(data => IsAscii(System.IO.Hashing.Crc32.HashToUInt32(data)));
        var crc = System.IO.Hashing.Crc32.HashToUInt32(content);
        for (var padding = 0; ; padding++)
        {
            var local = position + padding;
            var central = local + 30 + name.Length + content.Length;
            var record = central + 46 + name.Length;
            if (!IsAscii(local) || !IsAscii(central) || !IsAscii(record))
                continue;

            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            writer.Write(new byte[padding]);
            WriteEntry(writer, name, content, crc);
            WriteCentralRecord(writer, name, content, crc, (uint)local, extra: [], comment: []);
            WriteZip64EndRecords(writer, count: 1, record - central, central, record);
            return stream.ToArray();
        }

        static bool IsAscii(long value) => (value & 0x80808080) is 0;
    }

    /// <summary>
    /// Creates an archive byte by byte, as another tool may write it: an entry "real.txt" with an extra field or a comment
    /// that is created from its position, and optionally the zip64 records of the archive.
    /// </summary>
    public static byte[] CreateArchiveWithNestedRecords(Func<long, byte[]> createNested, bool inExtraField, bool zip64, byte[]? prefix = null)
    {
        var name = "real.txt"u8;
        var content = "real"u8.ToArray();
        var crc = System.IO.Hashing.Crc32.HashToUInt32(content);
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(prefix ?? []);
        var local = stream.Position;
        WriteEntry(writer, name, content, crc);
        var central = stream.Position;
        var nested = createNested(central + 46 + name.Length + (inExtraField ? 4 : 0));
        byte[] extra = inExtraField ? [0x77, 0x77, (byte)nested.Length, (byte)(nested.Length >> 8), .. nested] : [];
        WriteCentralRecord(writer, name, content, crc, (uint)local, extra, inExtraField ? [] : nested);
        var end = stream.Position;
        if (zip64)
        {
            WriteZip64EndRecords(writer, count: 1, end - central, central, end);
        }

        WriteEndRecord(writer, count: 1, end - central, central);
        return stream.ToArray();
    }

    public static void WriteEndRecord(BinaryWriter writer, int count, long size, long offset)
    {
        writer.Write("PK\u0005\u0006"u8);
        writer.Write(0);
        writer.Write((ushort)count);
        writer.Write((ushort)count);
        writer.Write((uint)size);
        writer.Write((uint)offset);
        writer.Write((ushort)0);
    }

    public static void WriteZip64EndRecords(BinaryWriter writer, long count, long size, long offset, long position)
    {
        writer.Write("PK\u0006\u0006"u8);
        writer.Write(44L);
        writer.Write((ushort)45);
        writer.Write((ushort)45);
        writer.Write(0L);
        writer.Write(count);
        writer.Write(count);
        writer.Write(size);
        writer.Write(offset);
        writer.Write("PK\u0006\u0007"u8);
        writer.Write(0);
        writer.Write(position);
        writer.Write(1);
    }

    private static void WriteEntry(BinaryWriter writer, ReadOnlySpan<byte> name, byte[] content, uint crc)
    {
        writer.Write("PK\u0003\u0004"u8);
        WriteCommonFields(writer, name, content, crc);
        writer.Write((ushort)0);
        writer.Write(name);
        writer.Write(content);
    }

    private static void WriteCentralRecord(BinaryWriter writer, ReadOnlySpan<byte> name, byte[] content, uint crc, uint offset, byte[] extra, byte[] comment)
    {
        writer.Write("PK\u0001\u0002"u8);
        writer.Write((ushort)20);
        WriteCommonFields(writer, name, content, crc);
        writer.Write((ushort)extra.Length);
        writer.Write((ushort)comment.Length);
        writer.Write(0);
        writer.Write(0);
        writer.Write(offset);
        writer.Write(name);
        writer.Write(extra);
        writer.Write(comment);
    }

    /// <summary>Writes the fields of both headers, from the version needed to the length of the name: a stored entry of 1980-01-01.</summary>
    private static void WriteCommonFields(BinaryWriter writer, ReadOnlySpan<byte> name, byte[] content, uint crc)
    {
        writer.Write((ushort)20);
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write((ushort)0);
        writer.Write((ushort)0x21);
        writer.Write(crc);
        writer.Write(content.Length);
        writer.Write(content.Length);
        writer.Write((ushort)name.Length);
    }

    /// <summary>Reads a stream to its end asynchronously, and disposes it.</summary>
    public static async Task<byte[]> ReadAllAsync(Stream stream, CancellationToken cancellationToken)
    {
        await using (stream)
        {
            using var copy = new MemoryStream();
            var buffer = new byte[5000];
            int read;
            while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
            {
                copy.Write(buffer, 0, read);
            }

            return copy.ToArray();
        }
    }

    /// <summary>Creates a stream that is not seekable, whose synchronous reads throw, and whose reads return at most <paramref name="maxReadLength"/> bytes.</summary>
    public static Stream CreateAsyncOnlyStream(byte[] data, int maxReadLength)
    {
        return new RestrictedStream(new MemoryStream(data, writable: false), new RestrictedStreamOptions
        {
            AllowReading = true,
            AllowAsynchronousCalls = true,
            MaxReadLength = maxReadLength,
        });
    }

    /// <summary>The content of the large entries is this chunk, repeated <see cref="LargeEntryChunkCount"/> times (64 MiB).</summary>
    public const int LargeEntryChunkLength = 1024 * 1024;

    public const int LargeEntryChunkCount = 64;

    /// <summary>
    /// The managed memory that writing or reading a large entry may allocate: a fraction of its length, so that the test fails
    /// when the content is buffered in memory.
    /// </summary>
    public const long LargeEntryMaxAllocatedBytes = 8 * 1024 * 1024;

    /// <summary>
    /// Creates pseudo-random data, which do not compress: a chunk is larger than the window of Deflate, so its repetitions
    /// do not compress either, and the compressed entry is larger than <see cref="LargeEntryMaxAllocatedBytes"/>. A test
    /// that buffers the compressed data fails too.
    /// </summary>
    public static byte[] CreateLargeEntryChunk() => Ppmd7Tests.CreateRandomData(LargeEntryChunkLength, seed: 42);

    public static uint GetLargeEntryCrc(byte[] chunk)
    {
        var crc = new System.IO.Hashing.Crc32();
        for (var i = 0; i < LargeEntryChunkCount; i++)
        {
            crc.Append(chunk);
        }

        return crc.GetCurrentHashAsUInt32();
    }

    public static void WriteLargeEntry(Stream stream, byte[] chunk)
    {
        for (var i = 0; i < LargeEntryChunkCount; i++)
        {
            stream.Write(chunk);
        }
    }

    /// <summary>Reads a stream to its end through <paramref name="buffer"/>, and returns its length and its CRC-32.</summary>
    public static (long Length, uint Crc) ReadLargeEntry(Stream stream, byte[] buffer)
    {
        var crc = new System.IO.Hashing.Crc32();
        long length = 0;
        int read;
        while ((read = stream.Read(buffer)) > 0)
        {
            crc.Append(buffer.AsSpan(0, read));
            length += read;
        }

        return (length, crc.GetCurrentHashAsUInt32());
    }

    /// <summary>A stream that refuses the synchronous reads and writes, as the bodies of the requests and responses of ASP.NET Core.</summary>
    public sealed class AsyncOnlyStream(Stream inner, bool seekable, int maxRead = 0) : Stream
    {
        /// <summary>Gets or sets an action run before each read.</summary>
        public Func<CancellationToken, Task>? Reading { get; set; }

        /// <summary>Gets or sets an action run after each write.</summary>
        public Action? Written { get; set; }

        public override bool CanRead => inner.CanRead;

        public override bool CanSeek => seekable;

        public override bool CanWrite => inner.CanWrite;

        public override long Length => seekable ? inner.Length : throw new NotSupportedException();

        public override long Position
        {
            get => seekable ? inner.Position : throw new NotSupportedException();
            set => inner.Position = seekable ? value : throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Reading is not null)
            {
                await Reading(cancellationToken);
            }

            // The caller must not rely on a read that completes synchronously
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            return inner.Read(buffer.Span[..(maxRead > 0 ? Math.Min(maxRead, buffer.Length) : buffer.Length)]);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            inner.Write(buffer.Span);
            Written?.Invoke();
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public override void Flush() => throw new InvalidOperationException("Synchronous operations are disallowed.");

        public override int Read(byte[] buffer, int offset, int count) => throw new InvalidOperationException("Synchronous operations are disallowed.");

        public override void Write(byte[] buffer, int offset, int count) => throw new InvalidOperationException("Synchronous operations are disallowed.");

        public override long Seek(long offset, SeekOrigin origin) => seekable ? inner.Seek(offset, origin) : throw new NotSupportedException();

        public override void SetLength(long value)
        {
            if (!seekable)
                throw new NotSupportedException();

            inner.SetLength(value);
        }
    }
}
