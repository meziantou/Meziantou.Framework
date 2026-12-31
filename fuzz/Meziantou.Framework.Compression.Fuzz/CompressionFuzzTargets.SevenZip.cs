using System.Buffers.Binary;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using Meziantou.Framework.Compression;
using Meziantou.Framework.Compression.Internals.SevenZip;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.CompressionFuzz;

public static partial class CompressionFuzzTargets
{
    private const string SevenZipTestDataPrefix = "TestData/SevenZip/";
    private const string SevenZipPassword = "password";

    // The decoders of the read target allocate at most 16 MiB
    private const long SevenZipMaxMemoryUsage = 16 * 1024 * 1024;

    private const int SevenZipMaxFolderSize = 1024 * 1024;
    private const int SevenZipHeaderMaxLength = 16 * 1024;

    // The invalid UTF-8 bytes are written as U+DC00 + byte (FuzzText)
    private static byte[][] SevenZipTokens =>
    FuzzDictionary.Binary([
        "7z\u00BC\u00AF'\u001C", "\u0000\u0004", "\u0001", "\u0002", "\u0003", "\u0004", "\u0005", "\u0006", "\u0007", "\u0008", "\u0009", "\u000A",
        "\u000B", "\u000C", "\u000D", "\u000E", "\u000F", "\u0010", "\u0011", "\u0012", "\u0013", "\u0014", "\u0015", "\u0016", "\u0017", "\u0018", "\u0019",
        "\u0003\u0001\u0001", "!", "\u0003\u0004\u0001", "\u0004\u0002\u0002", "\u0004\u0001\u0008", "\u0004\u0001\u0009", "\u0003\u0003\u0001\u001B",
        "\u0003\u0003\u0001\u0003", "\u0003\u0003\u0002\u0005", "\u0003\u0003\u0004\u0001", "\u0003\u0003\u0005\u0001", "\u0003\u0003\u0007\u0001",
        "\u0003\u0003\u0008\u0005", "\u0003\u0002\u0003\u0002", "\u0003\u0002\u0003\u0004", "\u000C\u0000\u0000\u00A0", "\u0003\u0000\u0000\u00A0", "\u001D\u0000\u0000\u00A0", "\u0006\u00F1\u0007\u0001", "\u0004\u00F7\u0011\u0001", "(\u00B5/\u00FD", "\u0013", "#", "$", "D", "\u00FF\u00FF\u00FF\u00FF",
    ]);

    /// <summary>
    /// <c>options, data</c>: a 7z archive, read with the password "password" when bit 0 of <c>options</c> is set, and read
    /// again after the stub of a self-extracting archive when bit 1 is set. The reader
    /// rejects an invalid archive with an <see cref="InvalidDataException"/>, a wrong password with an
    /// <see cref="ArchivePasswordException"/>, or a method it does not support with a <see cref="NotSupportedException"/>.
    /// Reading an archive twice gives the same entries, the content of each entry has its length and its CRC-32, and the
    /// entries can be read in any order.
    /// </summary>
    [FuzzTarget("7z-read")]
    [FuzzSeedSource(nameof(GetSevenZipReadSeeds))]
    [FuzzDictionary(nameof(SevenZipTokens))]
    internal static void SevenZipReadTarget(byte options, ReadOnlySpan<byte> data)
    {
        var bytes = data.ToArray();
        var readerOptions = new ArchiveReaderOptions
        {
            Password = (options & 1) is not 0 ? SevenZipPassword : null,
            MaxMemoryUsage = SevenZipMaxMemoryUsage,
        };

        List<(string Name, byte[]? Content)> first;
        try
        {
            first = ReadSevenZip(bytes, readerOptions, reverse: false);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArchivePasswordException or NotSupportedException)
        {
            return;
        }

        // The content is the same when the entries are read in reverse order (each folder is decoded again from its start)
        AssertSameEntries(first, ReadSevenZip(bytes, readerOptions, reverse: true));

        // The stub contains the signature too. It is the start of an archive when valid headers follow it, which the signature of
        // the archive is not
        if ((options & 2) is not 0 && bytes.AsSpan().StartsWith(SevenZipConstants.Signature))
        {
            AssertSameEntries(first, ReadSevenZip([.. "MZ, 7z\u00BC\u00AF'\u001C"u8, .. SevenZipConstants.Signature, .. bytes], readerOptions, reverse: false));
        }
    }

    /// <summary>
    /// <c>options, packed length (UInt16), packed streams, headers</c>: an archive whose signature header has the CRCs of
    /// these headers, so that the reader parses them. The documented exceptions are the same as for <c>7z-read</c>. Opening
    /// the archive and an entry stay under <see cref="ArchiveReaderOptions.MaxMemoryUsage"/>, opening the archive is fast, and
    /// the asynchronous reads give the same result as the synchronous ones without reading the archive synchronously. Reading
    /// the target of the link of an entry before its content does not change the content. Bit 0 of <c>options</c>: read with
    /// the password "password".
    /// </summary>
    [FuzzTarget("7z-header", MaxLength = SevenZipHeaderMaxLength)]
    [FuzzSeedSource(nameof(GetSevenZipHeaderSeeds))]
    [FuzzDictionary(nameof(SevenZipTokens))]
    internal static void SevenZipHeaderTarget(byte options, ReadOnlySpan<byte> data)
    {
        if (data.Length < 2)
            return;

        var packedLength = Math.Min(BinaryPrimitives.ReadUInt16LittleEndian(data), data.Length - 2);
        var bytes = CreateSevenZipArchive(data.Slice(2, packedLength), data[(2 + packedLength)..]);
        var readerOptions = new ArchiveReaderOptions
        {
            Password = (options & 1) is not 0 ? SevenZipPassword : null,
            MaxMemoryUsage = SevenZipMaxMemoryUsage,
            MaxEntryCount = 10_000,
            MaxKeyDerivationIterations = 1 << 20,
        };

        var before = GC.GetAllocatedBytesForCurrentThread();
        var start = Stopwatch.GetTimestamp();
        using var archive = TryOpenSevenZip(new MemoryStream(bytes, writable: false), readerOptions);

        // The headers can be encoded several times, and each buffer grows by copying the previous one
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        FuzzAssert.True(allocated <= 8 * SevenZipMaxMemoryUsage, $"Opening the archive allocates {allocated} bytes");

        // Thousands of times the usual duration, so that a slow machine does not fail
        var elapsed = Stopwatch.GetElapsedTime(start);
        FuzzAssert.True(elapsed < TimeSpan.FromSeconds(15), $"Opening the archive takes {elapsed}");
        if (archive is null)
            return;

        FuzzAssert.True(archive.Entries.Count <= readerOptions.MaxEntryCount, "The archive has more entries than MaxEntryCount");
        using var asyncStream = new AsyncOnlyFuzzStream(bytes);
        using var asyncArchive = TryOpenSevenZip(asyncStream, readerOptions);
        FuzzAssert.True(asyncArchive is not null, "The archive cannot be opened twice");
        asyncStream.IsAsyncOnly = true;
        using var contentArchive = TryOpenSevenZip(new MemoryStream(bytes, writable: false), readerOptions);
        for (var i = 0; i < archive.Entries.Count && i < 20; i++)
        {
            var entry = archive.Entries[i];

            // The time to read an entry depends on the size of its folder, which can be much larger than the archive
            if (entry.IsDirectory || entry.Item.Folder is { UnpackSize: > SevenZipMaxFolderSize })
                continue;

            before = GC.GetAllocatedBytesForCurrentThread();
            var expected = ReadContent(() => (entry.LinkTarget, entry.Open()));
            FuzzAssert.True(GC.GetAllocatedBytesForCurrentThread() - before <= 8 * SevenZipMaxMemoryUsage, "Reading an entry allocates more than the limit");

            var direct = ReadContent(() => (null, contentArchive!.Entries[i].Open()));
            FuzzAssert.Equal(expected.Exception, direct.Exception, "Reading the target of a link changes the error of the content");
            FuzzAssert.True(SameContent(expected.Content, direct.Content), "Reading the target of a link changes the content");

            // The stream completes each read synchronously
            var asyncEntry = asyncArchive.Entries[i];
            var actual = ReadContentAsync(async () => (await asyncEntry.GetLinkTargetAsync(CancellationToken.None).ConfigureAwait(false), await asyncEntry.OpenAsync(CancellationToken.None).ConfigureAwait(false))).GetAwaiter().GetResult();
            FuzzAssert.Equal(expected.Exception, actual.Exception, "The asynchronous reads do not fail as the synchronous ones");
            FuzzAssert.Equal(expected.LinkTarget, actual.LinkTarget, "The asynchronous reads do not give the same target");
            FuzzAssert.True(SameContent(expected.Content, actual.Content), "The asynchronous reads do not give the same content");
        }
    }

    /// <summary>Opens an archive, or returns <see langword="null"/> when the reader rejects it with a documented exception.</summary>
    private static SevenZipArchive? TryOpenSevenZip(MemoryStream stream, ArchiveReaderOptions options)
    {
        try
        {
            return new SevenZipArchive(stream, SevenZipArchiveMode.Read, leaveOpen: true, options, compressionOptions: null);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArchivePasswordException or NotSupportedException)
        {
            return null;
        }
    }

    private static (string? LinkTarget, byte[]? Content, Type? Exception) ReadContent(Func<(string? LinkTarget, Stream Stream)> open)
    {
        try
        {
            var (linkTarget, stream) = open();
            using (stream)
            {
                using var content = new MemoryStream();
                stream.CopyTo(content);
                return (linkTarget, content.ToArray(), null);
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or ArchivePasswordException or NotSupportedException)
        {
            return (null, null, ex.GetType());
        }
    }

    private static async Task<(string? LinkTarget, byte[]? Content, Type? Exception)> ReadContentAsync(Func<Task<(string? LinkTarget, Stream Stream)>> open)
    {
        try
        {
            var (linkTarget, stream) = await open().ConfigureAwait(false);
            await using (stream.ConfigureAwait(false))
            {
                using var content = new MemoryStream();
                await stream.CopyToAsync(content).ConfigureAwait(false);
                return (linkTarget, content.ToArray(), null);
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or ArchivePasswordException or NotSupportedException)
        {
            return (null, null, ex.GetType());
        }
    }

    /// <summary>Creates an archive with valid CRCs in its signature header.</summary>
    private static byte[] CreateSevenZipArchive(ReadOnlySpan<byte> packedStreams, ReadOnlySpan<byte> headers)
    {
        var result = new byte[SevenZipConstants.SignatureHeaderSize + packedStreams.Length + headers.Length];
        SevenZipConstants.Signature.CopyTo(result);
        result[7] = 4;
        BinaryPrimitives.WriteInt64LittleEndian(result.AsSpan(12), packedStreams.Length);
        BinaryPrimitives.WriteInt64LittleEndian(result.AsSpan(20), headers.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(28), System.IO.Hashing.Crc32.HashToUInt32(headers));
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8), System.IO.Hashing.Crc32.HashToUInt32(result.AsSpan(12, 20)));
        packedStreams.CopyTo(result.AsSpan(SevenZipConstants.SignatureHeaderSize));
        headers.CopyTo(result.AsSpan(SevenZipConstants.SignatureHeaderSize + packedStreams.Length));
        return result;
    }

    private static void AssertSameEntries(List<(string Name, byte[]? Content)> first, List<(string Name, byte[]? Content)> second)
    {
        FuzzAssert.Equal(first.Count, second.Count, "The number of entries changes between two reads");
        for (var i = 0; i < first.Count; i++)
        {
            FuzzAssert.Equal(first[i].Name, second[i].Name, "The name of an entry changes between two reads");
            FuzzAssert.True(SameContent(first[i].Content, second[i].Content), $"The content of the entry '{first[i].Name}' changes between two reads");
        }
    }

    private static List<(string Name, byte[]? Content)> ReadSevenZip(byte[] bytes, ArchiveReaderOptions options, bool reverse)
    {
        using var archive = new SevenZipArchive(new MemoryStream(bytes, writable: false), SevenZipArchiveMode.Read, leaveOpen: false, options, compressionOptions: null);
        var entries = archive.Entries;
        FuzzAssert.True(entries.Count <= bytes.Length * 8, "The archive has more entries than its headers can describe");
        var result = new (string Name, byte[]? Content)[entries.Count];
        var order = Enumerable.Range(0, entries.Count);
        if (reverse)
        {
            order = order.Reverse();
        }

        foreach (var index in order)
        {
            var entry = entries[index];
            FuzzAssert.True(ReferenceEquals(entry.Archive, archive), "An entry does not belong to its archive");
            _ = entry.LastWriteTime;
            _ = entry.CreationTime;
            _ = entry.LastAccessTime;
            _ = entry.Attributes;
            _ = entry.UnixFileMode;
            _ = entry.CompressedLength;
            if (entry.IsDirectory)
            {
                FuzzAssert.Equal(0L, entry.Length, "A directory has a length");
                FuzzAssert.True(entry.FullName.EndsWith('/', StringComparison.Ordinal), "The name of a directory does not end with '/'");
                result[index] = (entry.FullName, null);
                continue;
            }

            _ = entry.LinkTarget;
            using var stream = entry.Open();
            using var content = new MemoryStream();
            stream.CopyTo(content);
            FuzzAssert.Equal(entry.Length, content.Length, "The content of an entry does not have the length of the entry");
            if (entry.Crc32 is { } crc)
            {
                FuzzAssert.Equal(crc, System.IO.Hashing.Crc32.HashToUInt32(content.GetBuffer().AsSpan(0, (int)content.Length)), "The content of an entry does not have the CRC-32 of the entry");
            }

            result[index] = (entry.FullName, content.ToArray());
        }

        return [.. result];
    }

    private static bool SameContent(byte[]? a, byte[]? b) => a is null ? b is null : b is not null && a.AsSpan().SequenceEqual(b);

    /// <summary>
    /// <c>method, flags, filter, level, entries</c>: entries separated by <c>FF</c>, each <c>kind, name, 00, content</c> (kind 0:
    /// a file, 1: a directory, 2: a file that is not opened). The writer writes an archive that the reader reads back with
    /// the same entries, in the same order, with the same content. Bits of <c>flags</c>: 0 solid, 1 encrypted, 2 encrypted
    /// headers, 3 uncompressed headers, 4-7 the number of files of a solid folder.
    /// </summary>
    [FuzzTarget("7z-roundtrip", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetSevenZipRoundTripSeeds))]
    [FuzzDictionary(nameof(SevenZipTokens))]
    internal static void SevenZipRoundTripTarget(byte methodIndex, byte flags, byte filterIndex, byte levelByte, ReadOnlySpan<byte> data)
    {
        var method = FuzzReader.Pick(SevenZipWriterMethods, methodIndex);
        var filter = FuzzReader.Pick(Enum.GetValues<SevenZipFilter>(), filterIndex);
        var level = levelByte % 10;
        var encrypted = (flags & 2) is not 0;
        var options = new SevenZipCompressionOptions
        {
            Method = method,
            Filter = filter,
            Level = level,
            Solid = (flags & 1) is not 0,
            Password = encrypted ? SevenZipPassword : null,
            EncryptHeaders = encrypted && (flags & 4) is not 0,
            CompressHeaders = (flags & 8) is 0,
            SolidFileCount = flags >> 4,

            // The smallest dictionaries keep each input fast
            DictionarySize = 64 * 1024,

            // Small blocks, so that an entry can have several ones
            MaxDegreeOfParallelism = level is 2 or 6 ? 4 : 1,
            ParallelBlockSize = 4096,
        };

        var entries = new List<(string Name, int Kind, byte[] Content)>();
        foreach (var part in Split(data, 0xFF))
        {
            ReadOnlySpan<byte> span = part;
            var kind = FuzzReader.ReadByte(ref span) % 3;
            var name = SanitizeName(Encoding.Latin1.GetString(FuzzReader.ReadUntil(ref span, 0)));
            entries.Add((name, kind, kind is 0 ? span.ToArray() : []));
        }

        using var stream = new MemoryStream();
        using (var archive = new SevenZipArchive(stream, SevenZipArchiveMode.Create, leaveOpen: true, readerOptions: null, options))
        {
            foreach (var (name, kind, content) in entries)
            {
                var entry = archive.CreateEntry(kind is 1 ? name + "/" : name);
                if (kind is 0)
                {
                    using var entryStream = entry.Open();
                    entryStream.Write(content);
                }
            }
        }

        stream.Position = 0;
        var readerOptions = new ArchiveReaderOptions { Password = options.Password };
        using var result = new SevenZipArchive(stream, SevenZipArchiveMode.Read, leaveOpen: false, readerOptions, compressionOptions: null);
        FuzzAssert.Equal(entries.Count, result.Entries.Count, "The archive does not have the entries that are written");
        for (var i = 0; i < entries.Count; i++)
        {
            var (name, kind, content) = entries[i];
            var entry = result.Entries[i];
            FuzzAssert.Equal(kind is 1 ? name + "/" : name, entry.FullName, "The name of an entry changes");
            FuzzAssert.Equal(kind is 1, entry.IsDirectory, "An entry changes from a file to a directory, or the reverse");
            if (kind is 1)
                continue;

            FuzzAssert.Equal((long)content.Length, entry.Length, "The length of an entry changes");
            using var entryStream = entry.Open();
            using var actual = new MemoryStream();
            entryStream.CopyTo(actual);
            FuzzAssert.True(actual.ToArray().AsSpan().SequenceEqual(content), $"The content of the entry '{name}' changes");
        }
    }

    private static string SanitizeName(string name)
    {
        name = name.Replace('\0', '_').TrimEnd('/');
        return name.Length is 0 ? "file" : name;
    }

    private static List<byte[]> Split(ReadOnlySpan<byte> data, byte separator)
    {
        var result = new List<byte[]>();
        while (!data.IsEmpty && result.Count < 64)
        {
            result.Add(FuzzReader.ReadUntil(ref data, separator).ToArray());
        }

        return result;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSevenZipReadSeeds()
    {
        var assembly = typeof(CompressionFuzzTargets).Assembly;
        foreach (var resourceName in GetSevenZipResources(assembly))
        {
            using var stream = FuzzResources.Open(assembly, resourceName);
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            var name = resourceName[SevenZipTestDataPrefix.Length..];

            // This archive is longer than the inputs of the target: other seeds have the same method
            if (name is "zstd-large.7z")
                continue;

            var options = (byte)(name.Contains("encrypted", StringComparison.Ordinal) ? 1 : 0);
            yield return (name, [options, .. buffer.ToArray()]);
            if (name is "lzma2.7z")
            {
                yield return ("self-extracting-" + name, [2, .. buffer.ToArray()]);
            }
        }

        // The file "a", compressed with Zstandard: a frame of a raw block, whose window has 8 MiB
        byte[] frame = [0x28, 0xB5, 0x2F, 0xFD, 0x00, 0x68, 0x41, 0x00, 0x00, .. "content!"u8];
        yield return ("zstandard.7z", [0, .. CreateSevenZipArchive(frame,
        [
            0x01, 0x04, 0x06, 0x00, 0x01, 0x09, (byte)frame.Length, 0x00,
            0x07, 0x0B, 0x01, 0x00, 0x01, 0x24, 0x04, 0xF7, 0x11, 0x01, 0x05, 0x01, 0x05, 0x03, 0x00, 0x00, 0x0C, 0x08, 0x00, 0x00,
            0x05, 0x01, 0x11, 0x05, 0x00, (byte)'a', 0x00, 0x00, 0x00, 0x00, 0x00,
        ])]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSevenZipHeaderSeeds()
    {
        foreach (var (name, data) in GetSevenZipReadSeeds())
        {
            var archive = data.AsSpan(1).ToArray();
            if (!name.EndsWith(".7z", StringComparison.Ordinal) || name is "truncated.7z")
                continue;

            var packedLength = BinaryPrimitives.ReadInt64LittleEndian(archive.AsSpan(12));
            var headers = archive.AsSpan(SevenZipConstants.SignatureHeaderSize + (int)Math.Min(packedLength, archive.Length - SevenZipConstants.SignatureHeaderSize)).ToArray();
            if (packedLength + headers.Length > SevenZipHeaderMaxLength / 2)
                continue;

            var packedStreams = archive.AsSpan(SevenZipConstants.SignatureHeaderSize, (int)packedLength).ToArray();
            yield return (name, CreateHeaderSeed(data[0], packedStreams, headers));
            if (DecodeSevenZipHeaders(archive, headers) is { } decodedHeaders)
            {
                yield return ("decoded-" + name, CreateHeaderSeed(data[0], packedStreams, decodedHeaders));
            }
        }

        // The link of Windows "a", to "sub"
        byte[] link = [0x0C, 0, 0, 0xA0, 24, 0, 0, 0, 0, 0, 6, 0, 6, 0, 6, 0, 1, 0, 0, 0, .. "s\0u\0b\0s\0u\0b\0"u8];
        var size = (byte)link.Length;
        yield return ("windows-link", CreateHeaderSeed(0, link,
        [
            0x01, 0x04, 0x06, 0x00, 0x01, 0x09, size, 0x00, 0x07, 0x0B, 0x01, 0x00, 0x01, 0x01, 0x00, 0x0C, size, 0x00, 0x00,
            0x05, 0x01, 0x11, 0x05, 0x00, (byte)'a', 0x00, 0x00, 0x00, 0x15, 0x06, 0x01, 0x00, 0x20, 0x04, 0x00, 0x00, 0x00, 0x00,
        ]));

        // Two files of a folder, "a" and "b", with the attribute of the links and a content that is not a link
        yield return ("reparse-points-not-links", CreateHeaderSeed(0, "content!"u8.ToArray(),
        [
            0x01, 0x04, 0x06, 0x00, 0x01, 0x09, 0x08, 0x00, 0x07, 0x0B, 0x01, 0x00, 0x01, 0x01, 0x00, 0x0C, 0x08, 0x00, 0x08, 0x0D, 0x02, 0x09, 0x03, 0x00, 0x00,
            0x05, 0x02, 0x11, 0x09, 0x00, (byte)'a', 0x00, 0x00, 0x00, (byte)'b', 0x00, 0x00, 0x00, 0x15, 0x0A, 0x01, 0x00, 0x20, 0x04, 0x00, 0x00, 0x20, 0x04, 0x00, 0x00, 0x00, 0x00,
        ]));

        // Many packed streams, and many files in a folder: each one takes a byte
        yield return ("many-packed-streams", CreateHeaderSeed(0, [], [0x01, 0x04, 0x06, 0x00, 0xA0, 0x00, 0x09, .. new byte[0x2000], 0x00, 0x00, 0x00]));
        yield return ("many-files", CreateHeaderSeed(0, [],
        [
            0x01, 0x04, 0x06, 0x00, 0x01, 0x09, 0x00, 0x00, 0x07, 0x0B, 0x01, 0x00, 0x01, 0x01, 0x00, 0x0C, 0x00, 0x00, 0x08, 0x0D, 0xA8, 0x00, 0x09, .. new byte[0x27FF], 0x00, 0x00, 0x00,
        ]));
    }

    private static byte[] CreateHeaderSeed(byte options, byte[] packedStreams, ReadOnlySpan<byte> headers)
    {
        return [options, (byte)packedStreams.Length, (byte)(packedStreams.Length >> 8), .. packedStreams, .. headers];
    }

    /// <summary>Decodes the headers of an archive that are compressed or encrypted, or returns <see langword="null"/>.</summary>
    private static byte[]? DecodeSevenZipHeaders(byte[] archive, byte[] headers)
    {
        var reader = new SevenZipHeaderReader(headers);
        if (headers.Length is 0 || reader.ReadHeaderKind() != SevenZipPropertyId.EncodedHeader)
            return null;

        var streams = reader.ReadEncodedHeader();
        SevenZipHeaderReader.Locate(streams, SevenZipConstants.SignatureHeaderSize, archive.Length);
        var context = new SevenZipDecoderContext(new ArchiveReaderOptions { Password = SevenZipPassword });
        using var stream = SevenZipFolderDecoder.Open(new MemoryStream(archive, writable: false), streams.Folders[0], context);
        using var result = new MemoryStream();
        stream.CopyTo(result);
        return result.ToArray();
    }

    private static IEnumerable<string> GetSevenZipResources(Assembly assembly)
    {
        return assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith(SevenZipTestDataPrefix, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSevenZipRoundTripSeeds()
    {
        byte[] entries = [0, .. "a.txt"u8, 0, .. "Hello, 7z! Hello, 7z!"u8, 0xFF, 1, .. "dir"u8, 0, 0xFF, 2, .. "dir/empty.txt"u8, 0, 0xFF, 0, .. "app.exe"u8, 0, 0xE8, 1, 2, 3, 4, 0x90, 0xE8, 1, 2, 3, 4];
        var methods = SevenZipWriterMethods;
        for (var i = 0; i < methods.Length; i++)
        {
            yield return ($"{methods[i]}-solid", [(byte)i, 0x01, 0, 5, .. entries]);
            yield return ($"{methods[i]}-encrypted", [(byte)i, 0x02 | 0x04, 0, 1, .. entries]);
            yield return ($"{methods[i]}-max-level", [(byte)i, 0x01, 0, 9, .. entries]);
        }

        yield return ("filter-x86-uncompressed-headers", [0, 0x01 | 0x08 | 0x20, 2, 5, .. entries]);
        yield return ("empty", [0, 0, 0, 5]);
        byte[] largeEntry = [0, .. "large.bin"u8, 0, .. new byte[10_000], .. "Hello, 7z!"u8, 0xFF];
        yield return ("parallel-fast", [0, 0x01, 0, 2, .. largeEntry, .. entries]);
        yield return ("parallel-normal", [0, 0x02, 0, 6, .. largeEntry, .. entries]);
    }

    /// <summary>A stream whose synchronous reads fail, once the archive is open.</summary>
    private sealed class AsyncOnlyFuzzStream(byte[] data) : MemoryStream(data, writable: false)
    {
        public bool IsAsyncOnly { get; set; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            FuzzAssert.False(IsAsyncOnly, "The archive is read synchronously");
            return base.Read(buffer, offset, count);
        }

        public override int Read(Span<byte> buffer)
        {
            FuzzAssert.False(IsAsyncOnly, "The archive is read synchronously");
            return base.Read(buffer);
        }

        public override int ReadByte()
        {
            FuzzAssert.False(IsAsyncOnly, "The archive is read synchronously");
            return base.ReadByte();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var isAsyncOnly = IsAsyncOnly;
            IsAsyncOnly = false;
            var read = await base.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            IsAsyncOnly = isAsyncOnly;
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }
}
