using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;
using System.Text;
using Meziantou.Framework.Compression;
using Meziantou.Framework.Compression.Internals.Ppmd;
using Meziantou.Framework.Fuzzing;
using ZipArchive = Meziantou.Framework.Compression.ZipArchive;
using ZipCompressionMethod = Meziantou.Framework.Compression.ZipCompressionMethod;

namespace Meziantou.Framework.CompressionFuzz;

/// <summary>
/// The zip writer (<see cref="ZipArchive"/> in Create and Update modes) and the PPMd var.I encoder: the archives it writes
/// are read back unchanged by both zip readers, and the PPMd data decode to the encoded bytes.
/// </summary>
public static partial class CompressionFuzzTargets
{
    private const string ZipWriterPassword = "pässword";
    private const byte ZipWriterEntrySeparator = 0xFF;

    private static ZipCompressionMethod[] ZipWriterMethods =>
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

    private static ZipEncryption[] ZipWriterEncryptions => [ZipEncryption.None, ZipEncryption.ZipCrypto, ZipEncryption.Aes128, ZipEncryption.Aes192, ZipEncryption.Aes256];

    private static string[] ZipWriterTokens => ["ÿ", "\u0000", "\u0001", "\u0002", "/", "dir/", "é", "日本", "hello"];

    /// <summary>
    /// <c>method, encryption, options, entries</c>: the compression method and the encryption (indexes), the options (bit 0:
    /// a seekable output, bit 1: <see cref="Zip64Mode.Always"/>, bit 2: an update that deletes the first entry, bits 3-4: the
    /// compression level, bit 5: asynchronous writes to a stream that refuses the synchronous ones, where the links are
    /// files), then the entries separated by 0xFF: a kind (0 a file, 1 a directory, 2 a symbolic link, 3 a file
    /// with a Unix mode and a comment), the name, 0, and the content. The archive is read back by <see cref="ZipArchive"/> and
    /// by the forward-only reader, which return the names, the contents, the methods and the metadata written.
    /// </summary>
    [FuzzTarget("zip-roundtrip")]
    [FuzzSeedSource(nameof(GetZipRoundTripSeeds))]
    [FuzzDictionary(nameof(ZipWriterTokens))]
    internal static void ZipRoundTripTarget(ReadOnlySpan<byte> data)
    {
        var method = FuzzReader.Pick(ZipWriterMethods, FuzzReader.ReadByte(ref data));
        var encryption = FuzzReader.Pick(ZipWriterEncryptions, FuzzReader.ReadByte(ref data));
        var flags = FuzzReader.ReadByte(ref data);
        var seekable = (flags & 1) != 0;
        var level = ((flags >> 3) & 3) switch
        {
            0 => CompressionLevel.Fastest,
            1 => CompressionLevel.NoCompression,
            2 => CompressionLevel.Optimal,
            _ => CompressionLevel.SmallestSize,
        };

        // SmallestSize is slow and allocates large models: the fuzzer uses it for the fast methods only
        if (level is CompressionLevel.SmallestSize && method is ZipCompressionMethod.Lzma or ZipCompressionMethod.Xz or ZipCompressionMethod.Ppmd)
        {
            level = CompressionLevel.Fastest;
        }

        var options = new ZipCompressionOptions
        {
            CompressionMethod = method,
            CompressionLevel = level,
            Encryption = encryption,
            Password = encryption is ZipEncryption.None ? null : ZipWriterPassword,
            Zip64 = (flags & 2) != 0 ? Zip64Mode.Always : Zip64Mode.Auto,
        };

        var entries = new List<ZipFuzzEntry>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        while (!data.IsEmpty && entries.Count < 16)
        {
            var part = FuzzReader.ReadUntil(ref data, ZipWriterEntrySeparator);
            var kind = FuzzReader.ReadByte(ref part) % 4;
            if (kind is 2 && (flags & 32) != 0)
            {
                kind = 0;
            }

            var name = GetZipFuzzName(FuzzReader.ReadUntil(ref part, 0), entries.Count, isDirectory: kind is 1);
            if (!names.Add(name))
                continue;

            entries.Add(new ZipFuzzEntry(name, kind, kind is 1 ? [] : part.ToArray()));
        }

        var bytes = WriteZipFuzzEntriesAsync(entries, options, seekable, async: (flags & 32) != 0).GetAwaiter().GetResult();
        var readerOptions = new ArchiveReaderOptions { Password = ZipWriterPassword };
        AssertZipRoundTrip(bytes, entries, method, encryption, readerOptions);

        if ((flags & 4) != 0 && entries.Count > 0)
        {
            // An update copies the other entries without decoding them
            var updated = new MemoryStream();
            updated.Write(bytes);
            using (var archive = new ZipArchive(updated, ZipArchiveMode.Update, leaveOpen: true))
            {
                archive.Entries[0].Delete();
            }

            AssertZipRoundTrip(updated.ToArray(), entries.GetRange(1, entries.Count - 1), method, encryption, readerOptions);
        }
    }

    private static async Task<byte[]> WriteZipFuzzEntriesAsync(List<ZipFuzzEntry> entries, ZipCompressionOptions options, bool seekable, bool async)
    {
        using var output = new MemoryStream();
        using var stream = new ZipFuzzWriteStream(output, seekable, async);
        await WriteZipFuzzEntriesAsync(stream, entries, options, async).ConfigureAwait(false);
        return output.ToArray();
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The archive is disposed by DisposeZipFuzzAsync")]
    private static async Task WriteZipFuzzEntriesAsync(ZipFuzzWriteStream output, List<ZipFuzzEntry> entries, ZipCompressionOptions options, bool async)
    {
        var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true, readerOptions: null, options);
        try
        {
            archive.Comment = "fuzz é";
            foreach (var entry in entries)
            {
                await WriteZipFuzzEntryAsync(archive, entry, async).ConfigureAwait(false);
            }
        }
        finally
        {
            await DisposeZipFuzzAsync(archive, async).ConfigureAwait(false);
        }
    }

    private static async Task WriteZipFuzzEntryAsync(ZipArchive archive, ZipFuzzEntry entry, bool async)
    {
        if (entry.Kind is 1)
        {
            archive.CreateEntry(entry.Name);
            return;
        }

        if (entry.Kind is 2)
        {
            archive.CreateSymbolicLinkEntry(entry.Name, entry.LinkTarget);
            return;
        }

        var entryOptions = entry.Kind is 3 ? new ZipEntryOptions { UnixFileMode = (UnixFileMode)0x1A4, Comment = entry.Name } : null;
        var newEntry = archive.CreateEntry(entry.Name, entryOptions);
        var stream = async ? await newEntry.OpenAsync().ConfigureAwait(false) : newEntry.Open();
        try
        {
            // Writes of several sizes
            var content = entry.Content.AsMemory();
            var size = 1;
            while (!content.IsEmpty)
            {
                var length = Math.Min(size, content.Length);
                if (async)
                {
                    await stream.WriteAsync(content[..length]).ConfigureAwait(false);
                }
                else
                {
                    stream.Write(content.Span[..length]);
                }

                content = content[length..];
                size = (size * 5) + 1;
            }
        }
        finally
        {
            await DisposeZipFuzzAsync(stream, async).ConfigureAwait(false);
        }
    }

    private static async Task DisposeZipFuzzAsync<T>(T value, bool async)
        where T : IDisposable, IAsyncDisposable
    {
        if (async)
        {
            await value.DisposeAsync().ConfigureAwait(false);
        }
        else
        {
            value.Dispose();
        }
    }

    private static string[] ZipEndRecordsTokens =>
    [
        .. ZipTokens,
        "PK\u0006\u0006,\u0000\u0000\u0000\u0000\u0000\u0000\u0000-\u0000-\u0000\u0000\u0000\u0000\u0000\u0000\u0000\u0000\u0000",
        "PK\u0006\u0007\u0000\u0000\u0000\u0000",
        "\u0001\u0000\u0000\u0000\u0000\u0000\u0000\u0000\u0001\u0000\u0000\u0000\u0000\u0000\u0000\u0000",
        "\u0000\u0000\u0000\u0000\u0001\u0000\u0000\u0000",
    ];

    /// <summary>
    /// <c>options, trailer</c>: the last bytes of the central directory of an archive of one entry. They are the comment of an
    /// entry written by <see cref="ZipArchive"/> (to a seekable output or not, bit 0), then the comment or an extra field (bit
    /// 1) of an archive of another tool, with its zip64 records or not (bit 2), which is read and updated. Whatever the bytes
    /// look like, the archives written have this entry for every reader: when a zip64 locator precedes the end record, it is
    /// the one of the archive. The archive of another tool has this entry too, or is rejected if it has no zip64 records.
    /// </summary>
    [FuzzTarget("zip-end-records", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetZipEndRecordsSeeds))]
    [FuzzDictionary(nameof(ZipEndRecordsTokens))]
    internal static void ZipEndRecordsTarget(byte flags, ReadOnlySpan<byte> data)
    {
        // A comment that is ASCII has the same bytes in the archive
        var text = string.Create(data.Length, data, static (span, bytes) =>
        {
            for (var i = 0; i < span.Length; i++)
            {
                span[i] = (char)(bytes[i] & 0x7F);
            }
        });

        using var output = new MemoryStream();
        using (var stream = new ZipFuzzWriteStream(output, seekable: (flags & 1) != 0, async: false))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var entry = archive.CreateEntry("real.txt", new ZipEntryOptions { CompressionMethod = ZipCompressionMethod.Stored, Comment = text }).Open();
            entry.Write("real"u8);
        }

        AssertZipEndRecords(output.ToArray());

        var zip64 = (flags & 4) != 0;
        var original = CreateZipEndRecordsArchive(data, inExtraField: (flags & 2) != 0, zip64);
        using var updated = new MemoryStream();
        updated.Write(original);
        try
        {
            using var archive = new ZipArchive(updated, ZipArchiveMode.Update, leaveOpen: true);
            FuzzAssert.Equal(1, archive.Entries.Count, "The archive does not have one entry");
            FuzzAssert.Equal("real.txt", archive.Entries[0].FullName, "The entry is not the one of the archive");
            archive.Comment = "updated";
        }
        catch (InvalidDataException) when (!zip64)
        {
            FuzzAssert.True(updated.ToArray().AsSpan().SequenceEqual(original), "An archive that is rejected is changed");
            return;
        }

        AssertZipEndRecords(updated.ToArray());
    }

    private static void AssertZipEndRecords(byte[] data)
    {
        using (var archive = new ZipArchive(new MemoryStream(data, writable: false)))
        {
            FuzzAssert.Equal(1, archive.Entries.Count, "The archive does not have the entry written");
            FuzzAssert.Equal("real.txt", archive.Entries[0].FullName, "The entry is not the one written");
            using var content = archive.Entries[0].Open();
            FuzzAssert.True(ReadAllZipFuzz(content).AsSpan().SequenceEqual("real"u8), "The content is not the one written");
        }

        using (var archive = new System.IO.Compression.ZipArchive(new MemoryStream(data, writable: false), ZipArchiveMode.Read))
        {
            FuzzAssert.Equal(1, archive.Entries.Count, "System.IO.Compression does not read the entry written");
            FuzzAssert.Equal("real.txt", archive.Entries[0].FullName, "System.IO.Compression does not read the entry written");
        }

        // A reader that looks for the zip64 locator first
        var end = data.AsSpan().LastIndexOf("PK\u0005\u0006"u8);
        var endRecord = data.AsSpan(end);
        if (BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(end - 20)) is not 0x07064B50)
            return;

        var record = data.AsSpan(end - 20 - 56);
        FuzzAssert.True(record.StartsWith("PK\u0006\u0006"u8), "The zip64 locator does not follow a zip64 record");
        FuzzAssert.Equal(end - 20L - 56, BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(end - 20 + 8)), "The zip64 locator does not have the position of the zip64 record");
        FuzzAssert.Equal(1L, BinaryPrimitives.ReadInt64LittleEndian(record[32..]), "The zip64 record has another number of entries");
        FuzzAssert.Equal((long)BinaryPrimitives.ReadUInt32LittleEndian(endRecord[12..]), BinaryPrimitives.ReadInt64LittleEndian(record[40..]), "The zip64 record has another size");
        FuzzAssert.Equal((long)BinaryPrimitives.ReadUInt32LittleEndian(endRecord[16..]), BinaryPrimitives.ReadInt64LittleEndian(record[48..]), "The zip64 record has another offset");
    }

    /// <summary>Creates an archive of a stored entry "real.txt", whose central directory ends with a comment or an extra field.</summary>
    private static byte[] CreateZipEndRecordsArchive(ReadOnlySpan<byte> trailer, bool inExtraField, bool zip64)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        WriteZipFuzzHeader(writer, "real.txt"u8, "real"u8, localHeaderOffset: null, [], []);
        var central = stream.Position;
        WriteZipFuzzHeader(writer, "real.txt"u8, "real"u8, localHeaderOffset: 0, inExtraField ? [0x77, 0x77, (byte)trailer.Length, (byte)(trailer.Length >> 8), .. trailer] : [], inExtraField ? [] : trailer);
        var end = stream.Position;
        if (zip64)
        {
            WriteZipFuzzZip64Records(writer, end - central, central);
        }

        writer.Write("PK\u0005\u0006\u0000\u0000\u0000\u0000\u0001\u0000\u0001\u0000"u8);
        writer.Write((uint)(end - central));
        writer.Write((uint)central);
        writer.Write((ushort)0);
        return stream.ToArray();
    }

    /// <summary>Writes a local header and its content, or a central directory record when the offset of the local header is given.</summary>
    private static void WriteZipFuzzHeader(BinaryWriter writer, ReadOnlySpan<byte> name, ReadOnlySpan<byte> content, uint? localHeaderOffset, ReadOnlySpan<byte> extra, ReadOnlySpan<byte> comment)
    {
        writer.Write(localHeaderOffset is null ? "PK\u0003\u0004"u8 : "PK\u0001\u0002\u0014\u0000"u8);
        writer.Write("\u0014\u0000\u0000\u0000\u0000\u0000\u0000\u0000\u0021\u0000"u8);
        writer.Write(System.IO.Hashing.Crc32.HashToUInt32(content));
        writer.Write(content.Length);
        writer.Write(content.Length);
        writer.Write((ushort)name.Length);
        writer.Write((ushort)extra.Length);
        if (localHeaderOffset is { } offset)
        {
            writer.Write((ushort)comment.Length);
            writer.Write(0L);
            writer.Write(offset);
        }

        writer.Write(name);
        writer.Write(extra);
        writer.Write(localHeaderOffset is null ? content : comment);
    }

    private static void WriteZipFuzzZip64Records(BinaryWriter writer, long size, long offset)
    {
        writer.Write("PK\u0006\u0006\u002C\u0000\u0000\u0000\u0000\u0000\u0000\u0000\u002D\u0000\u002D\u0000"u8);
        writer.Write(0L);
        writer.Write(1L);
        writer.Write(1L);
        writer.Write(size);
        writer.Write(offset);
        writer.Write("PK\u0006\u0007\u0000\u0000\u0000\u0000"u8);
        writer.Write(offset + size);
        writer.Write(1);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetZipEndRecordsSeeds()
    {
        for (var flags = 0; flags < 8; flags++)
        {
            yield return ($"flags{flags}-empty", [(byte)flags]);
            yield return ($"flags{flags}-locator", [(byte)flags, .. "PK\u0006\u0007 - not a locator"u8]);

            // The positions of the comments in the archives written to a seekable output, then to another one, and the
            // positions of the comment and of the extra field of the other archive
            foreach (var position in new[] { 114, 130, 96, 100 })
            {
                yield return ($"flags{flags}-nested{position}", [(byte)flags, .. CreateNestedArchive(position)]);
            }
        }

        // A zip archive that ends with its zip64 records, at a position of another archive. Its content is padded so that the
        // bytes of its CRC-32 and of its offsets are less than 0x80
        static byte[] CreateNestedArchive(long position)
        {
            for (var index = 0; ; index++)
            {
                var content = Encoding.ASCII.GetBytes("nested " + index);
                var padding = Math.Max(0, 256 - (int)position);
                var local = position + padding;
                var central = local + 30 + 6 + content.Length;
                if ((System.IO.Hashing.Crc32.HashToUInt32(content) & 0x80808080) is not 0)
                    continue;

                using var stream = new MemoryStream();
                using var writer = new BinaryWriter(stream);
                writer.Write(new byte[padding]);
                WriteZipFuzzHeader(writer, "nested"u8, content, localHeaderOffset: null, [], []);
                WriteZipFuzzHeader(writer, "nested"u8, content, (uint)local, [], []);
                WriteZipFuzzZip64Records(writer, 46 + 6, central);
                return stream.ToArray();
            }
        }
    }

    /// <summary>
    /// <c>options, position, contents</c>: entries (their contents are separated by 0xFF) written to a stream (bit 0:
    /// seekable) with a method (bits 1-2) and an encryption (bits 3-4), synchronously or asynchronously (bit 5). The stream
    /// fails once, after <c>position</c> bytes (16 bits, little-endian). The caller gets the exception of the stream, and no
    /// end of central directory record is written after the failure.
    /// </summary>
    [FuzzTarget("zip-failed-write", MaxLength = 128 * 1024)]
    [FuzzSeedSource(nameof(GetZipFailedWriteSeeds))]
    internal static void ZipFailedWriteTarget(byte flags, byte positionLow, byte positionHigh, ReadOnlySpan<byte> data)
    {
        var async = (flags & 32) != 0;
        var encryption = ((flags >> 3) & 3) switch
        {
            1 => ZipEncryption.ZipCrypto,
            2 => ZipEncryption.Aes128,
            _ => ZipEncryption.None,
        };
        var options = new ZipCompressionOptions
        {
            CompressionMethod = ((flags >> 1) & 3) switch
            {
                0 => ZipCompressionMethod.Stored,
                1 => ZipCompressionMethod.Lzma,
                _ => ZipCompressionMethod.Deflate,
            },
            CompressionLevel = CompressionLevel.Fastest,
            Encryption = encryption,
            Password = encryption is ZipEncryption.None ? null : ZipWriterPassword,
        };

        var entries = new List<ZipFuzzEntry>();
        while (!data.IsEmpty && entries.Count < 8)
        {
            entries.Add(new ZipFuzzEntry("entry" + entries.Count, Kind: 0, FuzzReader.ReadUntil(ref data, ZipWriterEntrySeparator).ToArray()));
        }

        using var output = new MemoryStream();
        var failure = new IOException("The write fails");
        using var stream = new ZipFuzzWriteStream(output, seekable: (flags & 1) != 0, async) { Failure = failure, MaxLength = positionLow | (positionHigh << 8) };
        IOException? exception = null;
        try
        {
            WriteZipFuzzEntriesAsync(stream, entries, options, async).GetAwaiter().GetResult();
        }
        catch (IOException ex)
        {
            exception = ex;
        }

        FuzzAssert.Equal(stream.HasFailed, exception is not null, "A failed write is not reported");
        if (exception is not null)
        {
            FuzzAssert.True(ReferenceEquals(failure, exception), "The exception is not the one of the stream");
            FuzzAssert.True(!stream.HasEndOfCentralDirectory, "An end of central directory record is written after a failed write");
        }
    }

    /// <summary>
    /// <c>options, position, content</c>: an archive that is created, or updated (bit 0), is aborted after <c>position</c>
    /// bytes of the content of its second entry (16 bits, little-endian), before (bit 1) or after the stream of the entry is
    /// disposed. The method is the bits 2-3, the output is seekable or not (bit 4), and the archive is written asynchronously
    /// or not (bit 5). Nothing is written after the archive is aborted, and an updated archive is not changed.
    /// </summary>
    [FuzzTarget("zip-abort", MaxLength = 128 * 1024)]
    [FuzzSeedSource(nameof(GetZipAbortSeeds))]
    internal static void ZipAbortTarget(byte flags, byte positionLow, byte positionHigh, ReadOnlySpan<byte> data)
    {
        AbortZipFuzzAsync(flags, positionLow | (positionHigh << 8), data.ToArray()).GetAwaiter().GetResult();
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The archive and its streams are disposed by DisposeZipFuzzAsync")]
    private static async Task AbortZipFuzzAsync(byte flags, int position, byte[] content)
    {
        var update = (flags & 1) != 0;
        var abortsOpenEntry = (flags & 2) != 0;
        var async = (flags & 32) != 0;
        position = Math.Min(position, content.Length);
        var options = new ZipCompressionOptions
        {
            CompressionMethod = ((flags >> 2) & 3) switch
            {
                0 => ZipCompressionMethod.Stored,
                1 => ZipCompressionMethod.Lzma,
                2 => ZipCompressionMethod.BZip2,
                _ => ZipCompressionMethod.Deflate,
            },
            CompressionLevel = CompressionLevel.Fastest,
        };

        using var output = new MemoryStream();
        if (update)
        {
            using var original = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
            using var stream = original.CreateEntry("original").Open();
            stream.Write(content);
        }

        using var writeStream = new ZipFuzzWriteStream(output, seekable: (flags & 16) != 0, async);
        var archive = new ZipArchive(update ? output : writeStream, update ? ZipArchiveMode.Update : ZipArchiveMode.Create, leaveOpen: true, readerOptions: null, options);
        byte[] expected;
        try
        {
            if (update)
            {
                archive.GetEntry("original")!.Delete();
            }

            archive.CreateEntry("directory/");
            await WriteZipFuzzEntryAsync(archive, new ZipFuzzEntry("first", Kind: 0, content), async).ConfigureAwait(false);
            var second = archive.CreateEntry("second").Open();
            if (async)
            {
                await second.WriteAsync(content.AsMemory(0, position)).ConfigureAwait(false);
            }
            else
            {
                second.Write(content.AsSpan(0, position));
            }

            if (!abortsOpenEntry)
            {
                await DisposeZipFuzzAsync(second, async).ConfigureAwait(false);
            }

            archive.Abort();
            expected = output.ToArray();
            if (abortsOpenEntry)
            {
                AssertZipFuzzAborted(() => second.Write(content.AsSpan(position)));
                await DisposeZipFuzzAsync(second, async).ConfigureAwait(false);
            }

            AssertZipFuzzAborted(() => archive.CreateEntry("third"));
        }
        finally
        {
            await DisposeZipFuzzAsync(archive, async).ConfigureAwait(false);
        }

        FuzzAssert.True(output.ToArray().AsSpan().SequenceEqual(expected), "Data are written after the archive is aborted");
        if (update)
        {
            using var reader = new ZipArchive(output, ZipArchiveMode.Read, leaveOpen: true);
            using var stream = reader.GetEntry("original")!.Open();
            FuzzAssert.True(ReadAllZipFuzz(stream).AsSpan().SequenceEqual(content), "An aborted update changes the archive");
        }

        static void AssertZipFuzzAborted(Action action)
        {
            try
            {
                action();
            }
            catch (InvalidOperationException)
            {
                return;
            }

            FuzzAssert.True(condition: false, "An aborted archive can be written");
        }
    }

    private static void AssertZipRoundTrip(byte[] bytes, List<ZipFuzzEntry> entries, ZipCompressionMethod method, ZipEncryption encryption, ArchiveReaderOptions readerOptions)
    {
        using (var archive = new ZipArchive(new MemoryStream(bytes, writable: false), ZipArchiveMode.Read, leaveOpen: false, readerOptions, compressionOptions: null))
        {
            FuzzAssert.Equal("fuzz é", archive.Comment, "The comment of the archive does not round trip");
            FuzzAssert.Equal(entries.Count, archive.Entries.Count, "The archive does not have the entries written");
            for (var i = 0; i < entries.Count; i++)
            {
                var expected = entries[i];
                var entry = archive.Entries[i];
                FuzzAssert.Equal(expected.Name, entry.FullName, "The name of an entry does not round trip");
                FuzzAssert.Equal(expected.Kind is 1, entry.IsDirectory, "An entry is not a directory as written");
                if (expected.Kind is 1)
                    continue;

                if (expected.Kind is 2)
                {
                    FuzzAssert.Equal(expected.LinkTarget, entry.LinkTarget, "The target of a link does not round trip");
                    continue;
                }

                var expectedMethod = expected.Content.Length is 0 ? ZipCompressionMethod.Stored : method;
                FuzzAssert.Equal(expectedMethod, entry.CompressionMethod, "The method of an entry does not round trip");
                FuzzAssert.Equal(encryption, entry.EncryptionMethod, "The encryption of an entry does not round trip");
                FuzzAssert.Equal(expected.Content.LongLength, entry.Length, "The length of an entry does not round trip");
                using var stream = entry.Open();
                FuzzAssert.True(ReadAllZipFuzz(stream).AsSpan().SequenceEqual(expected.Content), "The content of an entry does not round trip");
                if (expected.Kind is 3)
                {
                    FuzzAssert.Equal((UnixFileMode?)(UnixFileMode)0x1A4, entry.UnixFileMode, "The Unix mode of an entry does not round trip");
                    FuzzAssert.Equal(expected.Name, entry.Comment, "The comment of an entry does not round trip");
                }
            }
        }

        // The forward-only reader finds the end of a streamed entry with its descriptor: a stored content that has a valid one is ambiguous
        if (encryption is ZipEncryption.None && entries.Exists(static entry => ContainsZipDescriptor(entry.WrittenContent)))
            return;

        // The forward-only reader, from a stream that is not seekable
        using var reader = ArchiveReader.Create(new ZipForwardOnlyStream(bytes, 7), readerOptions);
        var index = 0;
        while (reader.MoveToNextEntry())
        {
            FuzzAssert.True(index < entries.Count, "The forward-only reader returns more entries than written");
            var expected = entries[index++];
            var entry = reader.Entry!;
            FuzzAssert.Equal(expected.Name, entry.FullName, "The forward-only reader returns another name");
            if (expected.Kind is 1)
                continue;

            using var stream = reader.OpenEntryStream();
            var content = ReadAllZipFuzz(stream);
            FuzzAssert.True(content.AsSpan().SequenceEqual(expected.WrittenContent), "The forward-only reader returns another content");
        }

        FuzzAssert.Equal(entries.Count, index, "The forward-only reader does not return every entry");
    }

    /// <summary>
    /// Gets a value indicating whether a content has the data descriptor of the bytes before it (an optional signature, their
    /// CRC-32, and their length twice, on 4 or 8 bytes), followed by the signature of a record that can follow an entry.
    /// </summary>
    private static bool ContainsZipDescriptor(ReadOnlySpan<byte> content)
    {
        for (var end = 12; end + 4 <= content.Length; end++)
        {
            // A local header, a central header, or the archive extra data record
            if (BinaryPrimitives.ReadUInt32LittleEndian(content[end..]) is not (0x04034B50 or 0x02014B50 or 0x08064B50))
                continue;

            foreach (var (hasSignature, sizeLength) in ((bool, int)[])[(false, 4), (true, 4), (false, 8), (true, 8)])
            {
                var sizes = end - (2 * sizeLength);
                var start = sizes - (hasSignature ? 8 : 4);
                if (start < 0 || (hasSignature && BinaryPrimitives.ReadUInt32LittleEndian(content[start..]) is not 0x08074B50))
                    continue;

                if (ReadSize(content[sizes..], sizeLength) == (ulong)start
                    && ReadSize(content[(sizes + sizeLength)..], sizeLength) == (ulong)start
                    && BinaryPrimitives.ReadUInt32LittleEndian(content[(sizes - 4)..]) == System.IO.Hashing.Crc32.HashToUInt32(content[..start]))
                {
                    return true;
                }
            }
        }

        return false;

        static ulong ReadSize(ReadOnlySpan<byte> data, int length) => length is 4 ? BinaryPrimitives.ReadUInt32LittleEndian(data) : BinaryPrimitives.ReadUInt64LittleEndian(data);
    }

    /// <summary>
    /// <c>order, memory, restore, data</c>: the order (2 to 16), the memory size (64 KiB to 2 MiB), the restore method, then the
    /// data to encode with the PPMd var.I encoder of zip method 98, which decode to themselves with a known length and up to
    /// the end marker.
    /// </summary>
    [FuzzTarget("ppmd8-roundtrip", MaxLength = 8 * 1024)]
    [FuzzSeedSource(nameof(GetPpmd8RoundTripSeeds))]
    [FuzzDictionary(nameof(PpmdTokens))]
    internal static void Ppmd8RoundTripTarget(byte orderByte, byte memorySizeByte, byte restoreMethodByte, ReadOnlySpan<byte> data)
    {
        var order = 2 + (orderByte % 15);
        var memorySize = (1u << 16) << (memorySizeByte % 6);
        var restoreMethod = restoreMethodByte % 2;
        var input = data.ToArray();
        var encoded = EncodePpmd8(input, order, memorySize, restoreMethod);
        using (var decoder = new Ppmd8DecoderStream(new MemoryStream(encoded), order, memorySize, restoreMethod, input.Length, PpmdMaxMemoryUsage, leaveOpen: false))
        {
            FuzzAssert.True(ReadPpmdOutput(decoder).AsSpan().SequenceEqual(input), "The data does not round trip");
        }

        using (var decoder = new Ppmd8DecoderStream(new MemoryStream(encoded), order, memorySize, restoreMethod, outputLength: -1, PpmdMaxMemoryUsage, leaveOpen: false))
        {
            FuzzAssert.True(ReadPpmdOutput(decoder).AsSpan().SequenceEqual(input), "The data does not round trip up to the end marker");
        }

        FuzzAssert.True(EncodePpmd8(input, order, memorySize, restoreMethod).AsSpan().SequenceEqual(encoded), "The encoding is not deterministic");
    }

    private static byte[] EncodePpmd8(byte[] data, int order, uint memorySize, int restoreMethod)
    {
        using var output = new MemoryStream();
        using (var encoder = new Ppmd8EncoderStream(output, order, memorySize, restoreMethod, leaveOpen: true))
        {
            encoder.Write(data);
        }

        return output.ToArray();
    }

    private static string GetZipFuzzName(ReadOnlySpan<byte> bytes, int index, bool isDirectory)
    {
        // A name that round trips through UTF-8, without the characters the readers change (backslashes) or reject
        var text = Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(FuzzText.Decode(bytes)));
        var name = new StringBuilder(text.Length + 4);
        foreach (var c in text)
        {
            name.Append(c is '\\' or '\0' or '/' ? '_' : c);
        }

        if (name.Length is 0 or > 64)
        {
            name.Clear().Append("entry").Append(index);
        }

        return isDirectory ? name.Append('/').ToString() : name.ToString();
    }

    private static byte[] ReadAllZipFuzz(Stream stream)
    {
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    private static IEnumerable<(string Name, byte[] Data)> GetZipRoundTripSeeds()
    {
        // The cases of the unit tests: every method and encryption, on seekable and non-seekable outputs, with the files of
        // ZipArchiveWriteTests (an empty file, text, a small file, a directory and a nested file) and a link
        var text = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Range(0, 40).Select(i => $"Line {i}: the quick brown fox jumps over the lazy dog\n")));
        byte[] entries =
        [
            0, .. "empty.txt"u8, 0, ZipWriterEntrySeparator,
            0, .. "text.txt"u8, 0, .. text, ZipWriterEntrySeparator,
            0, .. "small.txt"u8, 0, .. "small"u8, ZipWriterEntrySeparator,
            1, .. "dir"u8, 0, ZipWriterEntrySeparator,
            3, .. "café.txt"u8.ToArray(), 0, .. "unicode"u8, ZipWriterEntrySeparator,
            2, .. "link"u8, 0, .. "text.txt"u8,
        ];

        for (var method = 0; method < 7; method++)
        {
            for (var encryption = 0; encryption < 5; encryption++)
            {
                var flags = (byte)((method + encryption) % 2 | (encryption is 4 ? 2 : 0) | (method is 1 ? 4 : 0) | ((encryption % 4) << 3));
                yield return ($"method{method}-encryption{encryption}", [(byte)method, (byte)encryption, flags, .. entries]);
                yield return ($"method{method}-encryption{encryption}-async", [(byte)method, (byte)encryption, (byte)(flags | 32), .. entries]);
            }
        }

        // A stored content that starts with the descriptor of an empty content, followed by each signature
        foreach (var (name, signature) in new (string, byte[])[] { ("local-header", [3, 4]), ("central-header", [1, 2]), ("end-of-central-directory", [5, 6]), ("descriptor", [7, 8]) })
        {
            yield return ("descriptor-in-content-" + name, [0, 0, 0, 0, .. "a"u8, 0, .. new byte[12], .. "PK"u8, .. signature, .. new byte[18]]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetZipFailedWriteSeeds()
    {
        byte[] contents = [.. "content of the first entry"u8, ZipWriterEntrySeparator, ZipWriterEntrySeparator, .. "content of the last entry"u8];
        for (var flags = 0; flags < 64; flags++)
        {
            foreach (var position in new byte[] { 0, 45, 90, 200 })
            {
                yield return ($"flags{flags}-position{position}", [(byte)flags, position, 0, .. contents]);
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetZipAbortSeeds()
    {
        for (var flags = 0; flags < 64; flags++)
        {
            foreach (var position in new byte[] { 0, 10, 255 })
            {
                yield return ($"flags{flags}-position{position}", [(byte)flags, position, 0, .. "content of the entries"u8]);
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetPpmd8RoundTripSeeds()
    {
        const string Prefix = "TestData/Ppmd/";
        var assembly = typeof(CompressionFuzzTargets).Assembly;
        var parameters = new (byte Order, byte Memory, byte Restore)[] { (6, 0, 0), (14, 1, 1), (0, 5, 0), (3, 2, 1) };
        var index = 0;
        foreach (var name in assembly.GetManifestResourceNames().Where(name => name.StartsWith(Prefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            var (order, memory, restore) = parameters[index++ % parameters.Length];
            yield return (name[Prefix.Length..], [order, memory, restore, .. ReadPpmdResource(assembly, name)]);
        }
    }

    private sealed record ZipFuzzEntry(string Name, int Kind, byte[] Content)
    {
        /// <summary>Gets the target of a link: its content, decoded as UTF-8 (not empty).</summary>
        public string LinkTarget => Encoding.UTF8.GetString(Content) is { Length: > 0 } target ? Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(target)) : "target";

        /// <summary>Gets the content of the entry in the archive: the one of a link is its target.</summary>
        public byte[] WrittenContent => Kind is 2 ? Encoding.UTF8.GetBytes(LinkTarget) : Content;
    }

    /// <summary>A write-only stream that has only synchronous writes or only asynchronous writes, and that can fail once, after a number of bytes.</summary>
    private sealed class ZipFuzzWriteStream(MemoryStream inner, bool seekable, bool async) : Stream
    {
        private long _written;

        public IOException? Failure { get; set; }

        public long MaxLength { get; set; }

        public bool HasFailed { get; private set; }

        /// <summary>Gets a value indicating whether an end of central directory record is written after the failure.</summary>
        public bool HasEndOfCentralDirectory { get; private set; }

        public override bool CanRead => false;

        public override bool CanSeek => seekable;

        public override bool CanWrite => true;

        public override long Length => seekable ? inner.Length : throw new NotSupportedException();

        public override long Position
        {
            get => seekable ? inner.Position : throw new NotSupportedException();
            set => inner.Position = seekable ? value : throw new NotSupportedException();
        }

        public override void Flush() => FuzzAssert.True(!async, "An asynchronous method flushes the stream synchronously");

        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => inner.SetLength(seekable ? value : throw new NotSupportedException());

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            FuzzAssert.True(!async, "An asynchronous method writes to the stream synchronously");
            WriteCore(buffer);
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            FuzzAssert.True(async, "A synchronous method writes to the stream asynchronously");
            WriteCore(buffer.Span);
            return ValueTask.CompletedTask;
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        private void WriteCore(ReadOnlySpan<byte> buffer)
        {
            if (Failure is not null && !HasFailed && _written + buffer.Length > MaxLength)
            {
                HasFailed = true;
                throw Failure;
            }

            HasEndOfCentralDirectory |= HasFailed && buffer.IndexOf("PK\u0005\u0006"u8) >= 0;
            _written += buffer.Length;
            inner.Write(buffer);
        }
    }
}
