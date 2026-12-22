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
            var expectedContent = expected.Kind is 2 ? Encoding.UTF8.GetBytes(expected.LinkTarget) : expected.Content;
            FuzzAssert.True(content.AsSpan().SequenceEqual(expectedContent), "The forward-only reader returns another content");
        }

        FuzzAssert.Equal(entries.Count, index, "The forward-only reader does not return every entry");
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
