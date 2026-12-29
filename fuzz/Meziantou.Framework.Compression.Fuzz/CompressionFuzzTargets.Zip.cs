using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using Meziantou.Framework.Compression;
using Meziantou.Framework.Compression.Internals.Deflate64;
using Meziantou.Framework.Compression.Internals.Zip;
using Meziantou.Framework.Compression.Internals.ZipLegacy;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.CompressionFuzz;

public static partial class CompressionFuzzTargets
{
    private const string ZipTestDataPrefix = "TestData/Zip/";
    private const string ZipLegacyTestDataPrefix = "TestData/ZipLegacy/";

    // The content read from an entry is at most 1 MB: deflate expands its input up to 1032 times
    private const int MaxZipEntryOutput = 1 << 20;

    private static string[] ZipTokens =>
    [
        "PK\u0003\u0004", "PK\u0001\u0002", "PK\u0005\u0006", "PK\u0006\u0006", "PK\u0006\u0007", "PK\u0007\u0008", "PK00",
        "\u0001\u0000", "\n\u0000", "UT", "ux", "up", "uc", "AE", "\u0001\u0000AE", "\u0002\u0000AE",
        "\u0000\u0000", "\b\u0000", "\t\u0000", "\f\u0000", "\u000E\u0000", "]\u0000", "_\u0000", "b\u0000", "c\u0000",
        "\u0001\u0000\u0018\u0000\u0000\u0000\u0000\u0000\u0000\u0000\u0000\u0000",
    ];

    /// <summary>
    /// <c>data</c>: a zip archive, read by <see cref="ZipArchive"/> with the password <c>password</c>. It rejects
    /// invalid data with an <see cref="InvalidDataException"/> (an <see cref="ArchivePasswordException"/> for a wrong
    /// password, a <see cref="NotSupportedException"/> for a method it does not support), and never throws anything else.
    /// The content of an entry that reads to its end has the length of the entry, and its CRC-32 when it is not encrypted.
    /// </summary>
    [FuzzTarget("zip-read", MaxLength = 64 * 1024)]
    [FuzzSeedSource(nameof(GetZipReadSeeds))]
    [FuzzDictionary(nameof(ZipTokens))]
    internal static void ZipReadTarget(ReadOnlySpan<byte> data)
    {
        var bytes = data.ToArray();
        try
        {
            using var archive = new ZipArchive(new MemoryStream(bytes, writable: false), System.IO.Compression.ZipArchiveMode.Read, leaveOpen: false, CreateZipOptions(), compressionOptions: null);
            FuzzAssert.True(archive.Entries.Count <= bytes.Length / 46, "The archive has more entries than its central directory can hold");
            foreach (var entry in archive.Entries)
            {
                _ = entry.Name;
                _ = entry.IsDirectory;
                _ = entry.LastWriteTime;
                _ = entry.Attributes;
                _ = entry.UnixFileMode;
                FuzzAssert.True(entry.CompressedLength >= 0 && entry.Length >= 0, "An entry of the central directory has a negative length");
                FuzzAssert.True(!entry.FullName.Contains('\\', StringComparison.Ordinal) || entry.Attributes is null, "A name of an MS-DOS entry has a backslash");
                var (content, error, complete) = ReadZipEntry(entry.Open);
                if (error is null && complete)
                {
                    FuzzAssert.Equal(entry.Length, (long)content!.Length, "The content of an entry does not have the length of the entry");
                    if (!entry.IsEncrypted)
                    {
                        FuzzAssert.Equal(entry.Crc32, System.IO.Hashing.Crc32.HashToUInt32(content), "The content of an entry does not have the CRC-32 of the entry");
                    }
                }

                try
                {
                    _ = entry.LinkTarget;
                }
                catch (Exception ex) when (IsZipFuzzException(ex))
                {
                }
            }
        }
        catch (Exception ex) when (IsZipFuzzException(ex))
        {
        }
    }

    /// <summary>
    /// <c>options, data</c>: a zip archive, read by the forward-only reader from a stream that is not seekable and whose reads
    /// return at most <c>1 + options * 16</c> bytes. It throws the exceptions of <c>zip-read</c> only. When the archive is
    /// made of the local headers and the contents of the entries of its central directory, in order and without data
    /// descriptors, and the local headers have the names, the methods, the encryption, the CRC and the sizes of the central
    /// directory (so that both readers decode the contents alike), followed by the central directory, and
    /// <see cref="ZipArchive"/> reads it, the forward-only reader returns the same entries with the same contents,
    /// or the same exception for each content.
    /// </summary>
    [FuzzTarget("zip-reader", MaxLength = 128 * 1024)]
    [FuzzSeedSource(nameof(GetZipReaderSeeds))]
    [FuzzDictionary(nameof(ZipTokens))]
    internal static void ZipReaderTarget(byte maxReadByte, ReadOnlySpan<byte> data)
    {
        var maxRead = 1 + (maxReadByte * 16);
        var bytes = data.ToArray();
        var forward = new List<(string Name, byte[]? Content, Type? Error, bool Complete)>();
        Type? forwardError = null;
        try
        {
            using var reader = ZipArchive.CreateForwardReader(new ZipForwardOnlyStream(bytes, maxRead), CreateZipOptions(), leaveOpen: false);
            while (reader.MoveToNextEntry())
            {
                var entry = reader.Entry!;
                _ = entry.Length;
                _ = entry.LastWriteTime;
                var (content, error, complete) = ReadZipEntry(reader.OpenEntryStream);
                forward.Add((entry.FullName, content, error, complete));
            }
        }
        catch (Exception ex) when (IsZipFuzzException(ex))
        {
            forwardError = ex.GetType();
        }

        if (!TryGetSimpleZipLayout(bytes, out var expected))
            return;

        FuzzAssert.Equal(null, forwardError, "The forward-only reader fails on an archive that the random-access reader reads");
        FuzzAssert.Equal(expected.Count, forward.Count, "The forward-only reader does not return the entries of the central directory");
        for (var i = 0; i < expected.Count; i++)
        {
            var (name, content, error, complete) = expected[i];
            FuzzAssert.Equal(name.Replace('\\', '/'), forward[i].Name, "The forward-only reader returns another name than the central directory");
            if (!complete || !forward[i].Complete)
                continue;

            FuzzAssert.Equal(error, forward[i].Error, "The readers do not fail alike on the content of an entry");
            if (error is null)
            {
                FuzzAssert.True(content.AsSpan().SequenceEqual(forward[i].Content), "The readers do not return the same content");
            }
        }
    }

    /// <summary>
    /// Reads the archive with <see cref="ZipArchive"/>, and returns its entries when the archive starts with the local
    /// header of its first entry, each entry is followed by the next one, the last one by the central directory, no entry has
    /// a data descriptor, and each local header has the fields of the central directory that the content depends on.
    /// </summary>
    private static bool TryGetSimpleZipLayout(byte[] bytes, out List<(string Name, byte[]? Content, Type? Error, bool Complete)> entries)
    {
        entries = [];
        try
        {
            using var archive = new ZipArchive(new MemoryStream(bytes, writable: false), System.IO.Compression.ZipArchiveMode.Read, leaveOpen: false, CreateZipOptions(), compressionOptions: null);
            var position = 0L;
            foreach (var entry in archive.Entries)
            {
                var info = entry.Info;
                if (info.LocalHeaderOffset != position || info.HasDataDescriptor || !HasSameZipLocalHeader(bytes, entry))
                    return false;

                var header = bytes.AsSpan((int)position);
                position += 30 + BinaryPrimitives.ReadUInt16LittleEndian(header[26..]) + BinaryPrimitives.ReadUInt16LittleEndian(header[28..]) + info.CompressedSize;
                var (content, error, complete) = ReadZipEntry(entry.Open);
                entries.Add((entry.FullName, content, error, complete));
            }

            // The forward-only reader stops at the central directory
            if (position + 4 > bytes.Length)
                return false;

            var signature = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan((int)position));
            if (signature is 0x02014B50 && entries.Count is 0)
            {
                // The central directory of an archive without entries has no header: this signature is in data prepended to
                // the archive. The forward-only reader skips them up to the first signature of a local header or of an end of
                // central directory record, so it finds the empty archive only when no local header signature comes first.
                var end = bytes.AsSpan().IndexOf("PK\u0005\u0006"u8);
                return bytes.AsSpan(0, end).IndexOf("PK\u0003\u0004"u8) < 0;
            }

            return signature is 0x02014B50 or 0x06054B50;
        }
        catch (Exception ex) when (IsZipFuzzException(ex))
        {
            return false;
        }
    }

    private static bool HasSameZipLocalHeader(byte[] bytes, ZipArchiveEntry entry)
    {
        var info = entry.Info;
        var local = bytes.AsSpan((int)info.LocalHeaderOffset);
        if (local.Length < 30 || BinaryPrimitives.ReadUInt32LittleEndian(local) is not 0x04034B50)
            return false;

        var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(local[26..]);
        var extraLength = BinaryPrimitives.ReadUInt16LittleEndian(local[28..]);
        if (local.Length < 30 + nameLength + extraLength)
            return false;

        // The fields that the forward-only reader reads from the local header to decode the content
        ZipEntryInfo localInfo;
        try
        {
            localInfo = ZipEntryInfo.ParseLocal(local[4..30], local.Slice(30, nameLength), local.Slice(30 + nameLength, extraLength), CreateZipOptions());
        }
        catch (InvalidDataException)
        {
            return false;
        }

        return localInfo.Flags == info.Flags
            && localInfo.RawMethod == info.RawMethod
            && localInfo.Method == info.Method
            && localInfo.Encryption == info.Encryption
            && localInfo.HasAesExtra == info.HasAesExtra
            && localInfo.AesVendorVersion == info.AesVendorVersion
            && localInfo.Crc == info.Crc
            && localInfo.DosTime == info.DosTime
            && localInfo.CompressedSize == info.CompressedSize
            && localInfo.UncompressedSize == info.UncompressedSize
            && string.Equals(localInfo.FullName, info.FullName.Replace('\\', '/'), StringComparison.Ordinal);
    }

    /// <summary>
    /// <c>options, data</c>: a zip archive, read asynchronously from a stream that refuses the synchronous reads and whose
    /// reads return at most <c>1 + options * 16</c> bytes, by the forward-only reader and by <see cref="ZipArchive"/>. They
    /// return the entries, the contents, the targets of the links and the exceptions of the synchronous methods.
    /// </summary>
    [FuzzTarget("zip-read-async", MaxLength = 128 * 1024)]
    [FuzzSeedSource(nameof(GetZipReaderSeeds))]
    [FuzzDictionary(nameof(ZipTokens))]
    internal static void ZipReadAsyncTarget(byte maxReadByte, ReadOnlySpan<byte> data)
    {
        var maxRead = 1 + (maxReadByte * 16);
        var bytes = data.ToArray();
        foreach (var forwardOnly in new[] { true, false })
        {
            var expected = ReadZipEntriesAsync(bytes, maxRead, forwardOnly, async: false).GetAwaiter().GetResult();
            var actual = ReadZipEntriesAsync(bytes, maxRead, forwardOnly, async: true).GetAwaiter().GetResult();
            FuzzAssert.Equal(expected.Error, actual.Error, "The asynchronous reads of the archive do not fail as the synchronous ones");
            FuzzAssert.Equal(expected.Entries.Count, actual.Entries.Count, "The asynchronous reads do not return the same entries");
            for (var i = 0; i < expected.Entries.Count; i++)
            {
                FuzzAssert.Equal(expected.Entries[i].Name, actual.Entries[i].Name, "The asynchronous reads return another name");
                FuzzAssert.Equal(expected.Entries[i].Error, actual.Entries[i].Error, "The asynchronous reads of a content do not fail as the synchronous ones");
                FuzzAssert.True(expected.Entries[i].Content.AsSpan().SequenceEqual(actual.Entries[i].Content), "The asynchronous reads return another content");
                FuzzAssert.Equal(expected.Entries[i].LinkTarget, actual.Entries[i].LinkTarget, "The asynchronous reads return another link target");
            }
        }
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The archive is disposed by the using declaration, whichever way it is opened")]
    private static async Task<(List<(string Name, byte[]? Content, Type? Error, string? LinkTarget)> Entries, Type? Error)> ReadZipEntriesAsync(byte[] bytes, int maxRead, bool forwardOnly, bool async)
    {
        var entries = new List<(string Name, byte[]? Content, Type? Error, string? LinkTarget)>();
        try
        {
            var stream = new ZipFuzzStream(bytes, maxRead, seekable: !forwardOnly, async);
            if (forwardOnly)
            {
                using var reader = ZipArchive.CreateForwardReader(stream, CreateZipOptions(), leaveOpen: false);
                while (async ? await reader.MoveToNextEntryAsync().ConfigureAwait(false) : reader.MoveToNextEntry())
                {
                    entries.Add(await ReadZipEntryAsync((ZipArchiveEntry)reader.Entry!, async).ConfigureAwait(false));
                }
            }
            else
            {
                using var archive = async
                    ? await ZipArchive.CreateAsync(stream, readerOptions: CreateZipOptions()).ConfigureAwait(false)
                    : new ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Read, leaveOpen: false, CreateZipOptions(), compressionOptions: null);
                foreach (var entry in archive.Entries)
                {
                    entries.Add(await ReadZipEntryAsync(entry, async).ConfigureAwait(false));
                }
            }

            return (entries, null);
        }
        catch (Exception ex) when (IsZipFuzzException(ex))
        {
            return (entries, ex.GetType());
        }
    }

    private static async Task<(string Name, byte[]? Content, Type? Error, string? LinkTarget)> ReadZipEntryAsync(ZipArchiveEntry entry, bool async)
    {
        try
        {
            using var stream = async ? await entry.OpenAsync().ConfigureAwait(false) : entry.Open();
            var (content, error) = await ReadZipFuzzStreamAsync(stream, async).ConfigureAwait(false);
            var linkTarget = error is not null ? null : async ? await entry.GetLinkTargetAsync(CancellationToken.None).ConfigureAwait(false) : entry.LinkTarget;
            return (entry.FullName, content, error, linkTarget);
        }
        catch (Exception ex) when (IsZipFuzzException(ex))
        {
            return (entry.FullName, null, ex.GetType(), null);
        }
    }

    /// <summary>Reads a stream, up to <see cref="MaxZipEntryOutput"/> bytes.</summary>
    private static async Task<(byte[]? Content, Type? Error)> ReadZipFuzzStreamAsync(Stream stream, bool async)
    {
        var output = new byte[MaxZipEntryOutput];
        try
        {
            var length = async
                ? await stream.ReadAtLeastAsync(output, output.Length, throwOnEndOfStream: false).ConfigureAwait(false)
                : stream.ReadAtLeast(output, output.Length, throwOnEndOfStream: false);
            return (output.AsSpan(0, length).ToArray(), null);
        }
        catch (Exception ex) when (IsZipFuzzException(ex))
        {
            return (null, ex.GetType());
        }
    }

    /// <summary>
    /// <c>method, options, length, data</c>: the data of a method (Shrink, Reduce with its 4 factors, Implode with its 4
    /// variants, Deflate and Deflate64), a maximum length of the asynchronous reads, and the length of the content (16 bits,
    /// little-endian). The decoders throw an <see cref="InvalidDataException"/> only, return the length, and decode alike with
    /// synchronous and with asynchronous reads.
    /// </summary>
    [FuzzTarget("zip-decoders", MaxLength = 64 * 1024)]
    [FuzzSeedSource(nameof(GetZipDecodersSeeds))]
    internal static void ZipDecodersTarget(byte method, byte maxReadByte, byte lengthLow, byte lengthHigh, ReadOnlySpan<byte> data)
    {
        method %= 11;
        var length = lengthLow | (lengthHigh << 8);
        var bytes = data.ToArray();
        using var decoder = CreateZipFuzzDecoder(method, length, new ZipFuzzStream(bytes, int.MaxValue, seekable: false, async: false));
        var expected = ReadZipFuzzStreamAsync(decoder, async: false).GetAwaiter().GetResult();
        using var asyncDecoder = CreateZipFuzzDecoder(method, length, new ZipFuzzStream(bytes, 1 + maxReadByte, seekable: false, async: true));
        var actual = ReadZipFuzzStreamAsync(asyncDecoder, async: true).GetAwaiter().GetResult();
        FuzzAssert.Equal(expected.Error, actual.Error, "The asynchronous reads do not fail as the synchronous ones");
        FuzzAssert.True(expected.Content.AsSpan().SequenceEqual(actual.Content), "The asynchronous reads return another content");
        FuzzAssert.True(method >= 9 || expected.Error is not null || expected.Content!.Length == length, "The content does not have its length");
    }

    private static Stream CreateZipFuzzDecoder(byte method, int length, Stream input) => method switch
    {
        0 => new ZipShrinkDecoderStream(input, length, leaveOpen: false),
        <= 4 => new ZipReduceDecoderStream(input, method, length, leaveOpen: false),
        <= 8 => new ZipImplodeDecoderStream(input, largeWindow: ((method - 5) & 1) != 0, literalTree: ((method - 5) & 2) != 0, length, leaveOpen: false),
        _ => new Deflate64DecoderStream(input, deflate64: method is 10, leaveOpen: false),
    };

    /// <summary>
    /// <c>options, data</c>: the content of a stored entry (bit 0: an encrypted entry, whose CRC-32 is not checked; bit 1: a
    /// zip64 entry) followed by its data descriptor, read from a stream whose reads return at most <c>1 + options / 4</c>
    /// bytes. The content ends at the first position of the descriptors that match, as found by checking every position.
    /// </summary>
    [FuzzTarget("zip-descriptor-scan", MaxLength = 128 * 1024)]
    [FuzzSeedSource(nameof(GetZipDescriptorScanSeeds))]
    [FuzzDictionary(nameof(ZipTokens))]
    internal static void ZipDescriptorScanTarget(byte options, ReadOnlySpan<byte> data)
    {
        var stored = (options & 1) is 0;
        var zip64 = (options & 2) is not 0;
        var expectedLength = -1;
        var expectedDescriptorLength = 0;
        var crc = new System.IO.Hashing.Crc32();
        for (var i = 0; i < data.Length && expectedLength < 0; i++)
        {
            if (ZipDataDescriptor.TryMatch(data[i..Math.Min(data.Length, i + ZipDataDescriptor.MaxLookahead)], i, stored ? crc.GetCurrentHashAsUInt32() : null, stored, zip64, requireNextSignature: true, out _, out expectedDescriptorLength))
            {
                expectedLength = i;
            }

            crc.Append(data.Slice(i, 1));
        }

        using var input = new PushbackStream(new ZipFuzzStream(data.ToArray(), options < 252 ? 1 + (options / 4) : int.MaxValue, seekable: false, async: false));
        using var stream = new ZipDescriptorScanStream(input, stored, zip64);
        using var content = new MemoryStream();
        try
        {
            stream.CopyTo(content);
            FuzzAssert.Equal(expectedLength, (int)content.Length, "The content does not end at the first descriptor");
            FuzzAssert.True(data.StartsWith(content.ToArray()), "The content is not the start of the data");
            FuzzAssert.Equal(expectedLength + expectedDescriptorLength, (int)input.Position, "The input is not after the descriptor");
        }
        catch (InvalidDataException)
        {
            FuzzAssert.Equal(-1, expectedLength, "The descriptor is not found");
        }
    }

    private static ArchiveReaderOptions CreateZipOptions() => new() { Password = "password", MaxMemoryUsage = 1 << 20 };

    private static bool IsZipFuzzException(Exception ex) => ex is InvalidDataException or ArchivePasswordException or NotSupportedException;

    /// <summary>Reads the content of an entry, up to <see cref="MaxZipEntryOutput"/> bytes.</summary>
    private static (byte[]? Content, Type? Error, bool Complete) ReadZipEntry(Func<Stream> open)
    {
        try
        {
            using var stream = open();
            using var output = new MemoryStream();
            var buffer = new byte[16 * 1024];
            int read;
            while ((read = stream.Read(buffer)) > 0)
            {
                output.Write(buffer, 0, read);
                if (output.Length > MaxZipEntryOutput)
                    return (null, null, false);
            }

            return (output.ToArray(), null, true);
        }
        catch (Exception ex) when (IsZipFuzzException(ex))
        {
            return (null, ex.GetType(), true);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetZipReadSeeds()
    {
        foreach (var (name, data) in GetZipTestFiles())
        {
            yield return (name, data);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetZipReaderSeeds()
    {
        foreach (var (name, data) in GetZipTestFiles())
        {
            yield return (name, [0, .. data]);
            yield return (name + "-large-reads", [255, .. data]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetZipDecodersSeeds()
    {
        foreach (var (name, data) in GetZipTestFiles())
        {
            var position = 0;
            var index = 0;
            while (position + 30 <= data.Length && BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(position)) is 0x04034B50)
            {
                var flags = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(position + 6));
                var method = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(position + 8));
                var compressedSize = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(position + 18));
                var length = (ushort)Math.Min(ushort.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(position + 22)));
                var start = position + 30 + BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(position + 26)) + BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(position + 28));
                if (compressedSize < 0 || start + (long)compressedSize > data.Length)
                    break;

                int? decoder = method switch
                {
                    1 => 0,
                    >= 2 and <= 5 => method - 1,
                    6 => 5 + ((flags >> 1) & 3),
                    8 => 9,
                    9 => 10,
                    _ => null,
                };
                if (decoder is { } value && (flags & 1) is 0)
                {
                    var content = data.AsSpan(start, Math.Min(compressedSize, 60_000)).ToArray();
                    yield return ($"{name}-{index}", [(byte)value, 255, (byte)length, (byte)(length >> 8), .. content]);
                    if (value is >= 5 and <= 8)
                    {
                        // The other size of the window
                        yield return ($"{name}-{index}-window", [(byte)(5 + ((value - 5) ^ 1)), 3, (byte)length, (byte)(length >> 8), .. content]);
                    }
                }

                position = start + compressedSize;
                index++;
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetZipDescriptorScanSeeds()
    {
        foreach (var length in new[] { 0, 1, 12, 100, 65_508, 65_536, 70_000 })
        {
            // The content has signatures
            var content = new byte[length];
            for (var i = 0; i < length; i++)
            {
                content[i] = "PK\u0007\u0008PK\u0001\u0002PKPPK\0"u8[i % 14];
            }

            var crc = System.IO.Hashing.Crc32.Hash(content);
            byte[] size = [(byte)length, (byte)(length >> 8), (byte)(length >> 16), 0];
            yield return ($"signature-{length}", [252, .. content, .. "PK\u0007\u0008"u8, .. crc, .. size, .. size, .. "PK\u0001\u0002"u8, 1, 2, 3]);
            yield return ($"no-signature-{length}", [252, .. content, .. crc, .. size, .. size, .. "PK\u0003\u0004"u8]);
            yield return ($"zip64-{length}", [254, .. content, .. "PK\u0007\u0008"u8, .. crc, .. size, 0, 0, 0, 0, .. size, 0, 0, 0, 0, .. "PK\u0001\u0002"u8]);
            yield return ($"encrypted-{length}", [101, .. content, .. "PK\u0007\u0008"u8, 1, 2, 3, 4, .. size, 5, 0, 0, 0, .. "PK\u0001\u0002"u8]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetZipTestFiles()
    {
        var assembly = typeof(CompressionFuzzTargets).Assembly;
        foreach (var resourceName in assembly.GetManifestResourceNames().Where(name => name.StartsWith(ZipTestDataPrefix, StringComparison.Ordinal) || name.StartsWith(ZipLegacyTestDataPrefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var stream = FuzzResources.Open(assembly, resourceName);
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            yield return ("zip-" + resourceName["TestData/".Length..].Replace('/', '-'), memory.ToArray());
        }

        // The extra field of AES (AE-2, which has no CRC-32) in entries that are not encrypted, with a valid and a wrong CRC-32
        foreach (var crcMask in new[] { 0u, 1u })
        {
            var content = "content"u8.ToArray();
            byte[] extra = [0x01, 0x99, 7, 0, 2, 0, (byte)'A', (byte)'E', 3, 0, 0];
            byte[] fields =
            [
                20, 0, .. new byte[8], .. BitConverter.GetBytes(System.IO.Hashing.Crc32.HashToUInt32(content) ^ crcMask),
                .. BitConverter.GetBytes(content.Length), .. BitConverter.GetBytes(content.Length), 1, 0, (byte)extra.Length, 0,
            ];
            byte[] local = [.. "PK\u0003\u0004"u8, .. fields, (byte)'a', .. extra, .. content];
            byte[] central = [.. "PK\u0001\u0002"u8, 20, 0, .. fields, .. new byte[14], (byte)'a', .. extra];
            byte[] end = [.. "PK\u0005\u0006"u8, 0, 0, 0, 0, 1, 0, 1, 0, .. BitConverter.GetBytes(central.Length), .. BitConverter.GetBytes(local.Length), 0, 0];
            yield return ($"zip-aes-extra-field-not-encrypted-{crcMask}", [.. local, .. central, .. end]);
        }
    }

    /// <summary>A stream that is not seekable, whose reads return at most a number of bytes.</summary>
    private sealed class ZipForwardOnlyStream(byte[] data, int maxRead) : Stream
    {
        private readonly MemoryStream _inner = new(data, writable: false);

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, Math.Min(count, maxRead));

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    /// <summary>A read-only stream that has only synchronous reads or only asynchronous reads, which return at most a number of bytes.</summary>
    private sealed class ZipFuzzStream(byte[] data, int maxRead, bool seekable, bool async) : Stream
    {
        private long _position;

        public override bool CanRead => true;

        public override bool CanSeek => seekable;

        public override bool CanWrite => false;

        public override long Length => seekable ? data.Length : throw new NotSupportedException();

        public override long Position
        {
            get => seekable ? _position : throw new NotSupportedException();
            set => _position = seekable ? value : throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            FuzzAssert.True(!async, "An asynchronous method reads the stream synchronously");
            return ReadCore(buffer);
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            FuzzAssert.True(async, "A synchronous method reads the stream asynchronously");
            return new(ReadCore(buffer.Span));
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        private int ReadCore(Span<byte> buffer)
        {
            if (_position >= data.Length)
                return 0;

            var length = Math.Min(Math.Min(buffer.Length, maxRead), data.Length - (int)_position);
            data.AsSpan((int)_position, length).CopyTo(buffer);
            _position += length;
            return length;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            Position = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => Position + offset,
                _ => Length + offset,
            };
            return _position;
        }

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
