using System.Buffers.Binary;
using System.IO.Hashing;
using System.Security.Cryptography;
using Meziantou.Framework.Compression;
using Meziantou.Framework.Compression.Internals.Rar;
using Meziantou.Framework.Compression.Tests;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.CompressionFuzz;

public static partial class CompressionFuzzTargets
{
    private const string RarTestDataPrefix = "TestData/Rar/";
    private const string RarPassword = "password";

    // The decoders may allocate 16 MiB, and the targets read at most 4 MiB of content
    private const long RarMaxMemoryUsage = 16 * 1024 * 1024;
    private const int RarMaxOutput = 4 * 1024 * 1024;

    // The key derivation of RAR5 runs 2 * 2^count iterations: the seeds use 2^15
    private const int RarMaxKdfCount = 16;

    // The buffers of the reader, and the entries: an entry takes at least 7 bytes of the archive
    private const long RarMaxHeaderAllocation = 512 * 1024;
    private const long RarMaxHeaderAllocationPerByte = 64;

    // The model of the decoder of a comment or a link, its other buffers, and the content
    private const long RarMaxContentAllocation = RarMaxMemoryUsage + (4 * 1024 * 1024);

    // A PPMd block of RAR4 may need a larger model than the previous one, which the decoder drops first: the limit applies to
    // each model. Each one has at least twice the size of the previous one, but the last one, which has at most the limit: the
    // last two are at most twice the limit, and the ones before them are smaller than the limit together
    private const long Rar4MaxContentAllocation = RarMaxContentAllocation + (2 * RarMaxMemoryUsage);

    // The window of a decoder whose dictionary is not a single array: the smallest one, and one that has the largest filter
    // block of RAR5 (4 MiB). The window of the library has 64 MiB
    private const long RarSmallSplitWindowSize = 0x40000;
    private const long RarFilterSplitWindowSize = 0x800000;

    private static byte[][] RarTokens =>
    FuzzDictionary.Binary([
        "Rar!\u001A\u0007\u0000", "Rar!\u001A\u0007\u0001\u0000", "RE~^", "MZ",
        "s", "t", "u", "w", "x", "z", "{", "\u0080\u0080", "\u0000\u0080", "ÿÿÿÿ",
        "CMT", "QO", "ACL", "STM", "RR", "\u0001", "\u0002", "\u0003", "\u0004", "\u0005", "\u0006", "\u0007",
    ]);

    private static IEnumerable<(string Name, byte[] Data)> GetRar5UnpackSeeds() => GetRarUnpackSeeds(rar5: true);

    private static IEnumerable<(string Name, byte[] Data)> GetRar29UnpackSeeds() => GetRarUnpackSeeds(rar5: false);

    /// <summary>
    /// <c>options, data</c>: the BLAKE2sp hash of <c>data</c>, the hash of RAR5 entries, computed at once, without the
    /// vectorized code, and from chunks whose sizes come from <c>options</c>. The three hashes are equal.
    /// </summary>
    [FuzzTarget("rar-blake2sp", MaxLength = 128 * 1024)]
    [FuzzSeedSource(nameof(GetRarBlake2spSeeds))]
    [FuzzDictionary(nameof(RarTokens))]
    internal static void RarBlake2spTarget(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
            return;

        var options = data[0];
        data = data[1..];
        var expected = Convert.ToHexStringLower(Blake2sp.Hash(data));

        var scalar = new Blake2sp(vectorize: false);
        scalar.Append(data);
        FuzzAssert.Equal(expected, Convert.ToHexStringLower(scalar.GetHash()), "The scalar code and the vectorized code of BLAKE2sp return other hashes");

        // Chunks of 0 to 1100 bytes: around the 512-byte stripes and the 960 bytes that stay pending until the end
        var incremental = new Blake2sp();
        var chunk = 0;
        while (!data.IsEmpty)
        {
            var count = Math.Min(data.Length, ((options + 1) * (chunk + 7) * 37) % 1101);
            incremental.Append(data[..count]);
            data = data[count..];
            chunk++;
        }

        FuzzAssert.Equal(expected, Convert.ToHexStringLower(incremental.GetHash()), "BLAKE2sp returns another hash when the data are appended in chunks");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetRarBlake2spSeeds()
    {
        // The data of the unit tests, and the content of the RAR test files
        foreach (var length in (int[])[0, 512, 513, 960, 961, 1500, 5120])
        {
            var data = new byte[length + 1];
            for (var i = 1; i < data.Length; i++)
            {
                data[i] = (byte)((i - 1) % 251);
            }

            data[0] = (byte)length;
            yield return ("modulo251-" + length.ToString(System.Globalization.CultureInfo.InvariantCulture), data);
        }

        yield return ("abc", "\u0000abc"u8.ToArray());
        foreach (var (name, data) in GetRarTestFiles())
        {
            yield return (name, [(byte)data.Length, .. data]);
        }
    }

    /// <summary>
    /// <c>options, data</c>: a RAR archive, read by <see cref="RarArchive"/> with the password <c>password</c> when bit 0 of
    /// <c>options</c> is set. Every entry is read, with at most 4 MiB of content in total. The archive rejects invalid data
    /// with an <see cref="InvalidDataException"/>, an <see cref="ArchivePasswordException"/> or a <see cref="NotSupportedException"/>,
    /// and an entry read to its end has its length.
    /// </summary>
    [FuzzTarget("rar-read", MaxLength = 128 * 1024)]
    [FuzzSeedSource(nameof(GetRarArchiveSeeds))]
    [FuzzDictionary(nameof(RarTokens))]
    internal static void RarReadTarget(byte options, ReadOnlySpan<byte> data)
    {
        ReadRarArchive(data.ToArray(), (options & 1) != 0 ? RarPassword : null);
    }

    /// <summary>
    /// <c>options, data</c>: a RAR archive, read by the forward-only reader from a stream that cannot seek and whose reads
    /// return at most <c>1 + options / 2</c> bytes. When both the forward-only reader and <see cref="RarArchive"/> read the
    /// whole archive, they return the same entries, and the same content for the entries they both read to their end.
    /// </summary>
    [FuzzTarget("rar-reader", MaxLength = 128 * 1024)]
    [FuzzSeedSource(nameof(GetRarArchiveSeeds))]
    [FuzzDictionary(nameof(RarTokens))]
    internal static void RarReaderTarget(byte options, ReadOnlySpan<byte> data)
    {
        var password = (options & 1) != 0 ? RarPassword : null;
        var bytes = data.ToArray();
        var expected = ReadRarArchive(bytes, password);
        List<RarEntrySummary>? actual = [];
        try
        {
            using var reader = RarArchive.CreateForwardReader(new RarShortReadStream(bytes, 1 + (options >> 1)), CreateRarOptions(password), leaveOpen: false);
            var total = 0L;
            while (reader.MoveToNextEntry())
            {
                actual.Add(ReadRarEntry((RarArchiveEntry)reader.Entry!, ref total));
            }
        }
        catch (Exception ex) when (IsRarError(ex))
        {
            actual = null;
        }

        if (expected is null || actual is null)
            return;

        FuzzAssert.Equal(string.Join('\n', expected.Select(entry => entry.Name)), string.Join('\n', actual.Select(entry => entry.Name)), "The forward-only reader returns other entries than RarArchive");
        for (var i = 0; i < expected.Count; i++)
        {
            FuzzAssert.Equal(expected[i].Length, actual[i].Length, $"The forward-only reader returns another length for the entry '{expected[i].Name}'");
            if (expected[i].Hash is not null && actual[i].Hash is not null && !expected[i].IsHardLink)
            {
                FuzzAssert.Equal(expected[i].Hash, actual[i].Hash, $"The forward-only reader returns another content for the entry '{expected[i].Name}'");
            }
        }
    }

    /// <summary>
    /// <c>options, data</c>: a RAR archive whose headers get a valid CRC, so that the parser reads the fields that the fuzzer
    /// changes. Reading the headers allocates at most a multiple of the size of the archive, whatever the sizes that the
    /// headers declare. When both <see cref="RarArchive"/> and the asynchronous methods of the forward-only reader read the
    /// whole archive, they return the same entries. The stream of the reader returns at most <c>1 + options</c> bytes per read.
    /// </summary>
    [FuzzTarget("rar-headers", MaxLength = 64 * 1024)]
    [FuzzSeedSource(nameof(GetRarHeadersSeeds))]
    [FuzzDictionary(nameof(RarTokens))]
    internal static void RarHeadersTarget(byte options, ReadOnlySpan<byte> data)
    {
        var bytes = data.ToArray();
        SetRarHeaderCrcs(bytes);
        List<(string Name, long Length)>? expected = null;
        var hasSolidEntry = false;
        var stream = new MemoryStream(bytes, writable: false);
        var archiveOptions = CreateRarOptions(password: null);
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        try
        {
            using var archive = new RarArchive(stream, archiveOptions);
            allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
            expected = [.. archive.Entries.Select(entry => (entry.FullName, entry.Length))];
            hasSolidEntry = archive.IsSolid || archive.Entries.Any(entry => entry.IsSolid);
        }
        catch (Exception ex) when (IsRarError(ex))
        {
            allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        }

        CheckRarHeaderAllocation(bytes, allocated);
        List<(string Name, long Length)>? actual = [];
        allocated = GC.GetAllocatedBytesForCurrentThread();
        try
        {
            using var reader = RarArchive.CreateForwardReader(new RarShortReadStream(bytes, 1 + options), archiveOptions, leaveOpen: false);
            while (reader.MoveToNextEntryAsync().AsTask().GetAwaiter().GetResult())
            {
                actual.Add((reader.Entry!.FullName, reader.Entry.Length));
            }
        }
        catch (Exception ex) when (IsRarError(ex))
        {
            actual = null;
        }

        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        if (expected is null)
            return;

        // The reader decodes the solid entries that it skips
        if (!hasSolidEntry)
        {
            CheckRarHeaderAllocation(bytes, allocated);
        }

        if (actual is null)
            return;

        FuzzAssert.Equal(string.Join('\n', expected), string.Join('\n', actual), "The asynchronous methods of the forward-only reader return other entries than RarArchive");
    }

    private static void CheckRarHeaderAllocation(byte[] archive, long allocated)
    {
        // A comment is decoded with the headers, and the reader decodes the target of the links of RAR4. The headers of RAR4
        // are not larger than 64 KiB
        long maximum;
        if (!archive.AsSpan().StartsWith("Rar!\u001A\u0007\u0001\u0000"u8))
        {
            maximum = Rar4MaxContentAllocation;
        }
        else
        {
            maximum = archive.AsSpan().IndexOf("CMT"u8) >= 0 ? RarMaxContentAllocation : RarMaxHeaderAllocation;
        }

        maximum += RarMaxHeaderAllocationPerByte * archive.Length;
        FuzzAssert.True(allocated <= maximum, $"Reading the headers of an archive of {archive.Length} bytes allocates {allocated} bytes");
    }

    /// <summary>Writes the CRC of each header of an archive whose headers are not encrypted.</summary>
    private static void SetRarHeaderCrcs(Span<byte> data)
    {
        if (data.StartsWith("Rar!\u001A\u0007\u0001\u0000"u8))
        {
            data = data[8..];
            while (data.Length > 4)
            {
                var header = data[4..];
                if (!TryReadRarVInt(header, out var size, out var sizeLength) || size > (ulong)(header.Length - sizeLength))
                    return;

                header = header[..(sizeLength + (int)size)];
                BinaryPrimitives.WriteUInt32LittleEndian(data, Crc32.HashToUInt32(header));
                data = data[(4 + header.Length)..];

                // The type, the flags, the size of the extra area, and the size of the data that follow the header
                header = header[sizeLength..];
                if (!TryReadRarVInt(header, out _, out var length) || !TryReadRarVInt(header[length..], out var flags, out var flagsLength))
                    return;

                header = header[(length + flagsLength)..];
                if ((flags & 1) != 0)
                {
                    if (!TryReadRarVInt(header, out _, out length))
                        return;

                    header = header[length..];
                }

                if ((flags & 2) != 0)
                {
                    if (!TryReadRarVInt(header, out var dataSize, out _) || dataSize > (ulong)data.Length)
                        return;

                    data = data[(int)dataSize..];
                }
            }
        }
        else if (data.StartsWith("Rar!\u001A\u0007\u0000"u8))
        {
            data = data[7..];
            while (data.Length >= 7)
            {
                var type = data[2];
                var flags = BinaryPrimitives.ReadUInt16LittleEndian(data[3..]);
                var size = BinaryPrimitives.ReadUInt16LittleEndian(data[5..]);
                if (size < 7 || size > data.Length)
                    return;

                // The files, the services, and the other blocks with the flag 0x8000 are followed by data
                var dataSize = size >= 11 && ((flags & 0x8000) != 0 || type is 0x74 or 0x7A) ? BinaryPrimitives.ReadUInt32LittleEndian(data[7..]) : 0;

                // The CRC of a comment does not cover its text
                var crcLength = type is 0x75 ? Math.Min(13, (int)size) : size;
                BinaryPrimitives.WriteUInt16LittleEndian(data, (ushort)Crc32.HashToUInt32(data[2..crcLength]));
                data = data[size..];
                if (dataSize > data.Length)
                    return;

                data = data[(int)dataSize..];
            }
        }
    }

    private static bool TryReadRarVInt(ReadOnlySpan<byte> data, out ulong value, out int length)
    {
        value = 0;
        for (length = 0; length < Math.Min(10, data.Length);)
        {
            var b = data[length];
            value |= (ulong)(b & 0x7F) << (7 * length);
            length++;
            if ((b & 0x80) is 0)
                return true;
        }

        return false;
    }

    /// <summary>The test files that are small, or their first headers.</summary>
    private static IEnumerable<(string Name, byte[] Data)> GetRarHeadersSeeds()
    {
        foreach (var (name, data) in GetRarTestFiles())
        {
            yield return (name, [(byte)data.Length, .. data.AsSpan(0, Math.Min(data.Length, 8 * 1024))]);
        }
    }

    /// <summary>
    /// <c>dictionary, size (3 bytes), chunk, data</c>: the compressed data of a RAR5 file. The decoder rejects invalid data
    /// with an <see cref="InvalidDataException"/>, returns at most the size of the file, allocates little, and returns the
    /// same bytes whatever the size of the reads, the way it reads its input, the size of its window, and its previous file.
    /// </summary>
    [FuzzTarget("rar5-unpack", MaxLength = 64 * 1024)]
    [FuzzSeedSource(nameof(GetRar5UnpackSeeds))]
    [FuzzDictionary(nameof(RarTokens))]
    internal static void Rar5UnpackTarget(byte dictionary, ReadOnlySpan<byte> data)
    {
        var header = new RarFileHeader
        {
            Format = RarFormatVersion.Rar5,
            UnpackVersion = (dictionary & 0x80) != 0 ? 70 : 50,
            Method = 3,
            DictionarySize = 0x20000L << (dictionary & 0xF),
            UnpackedSize = ReadRarSize(ref data),
        };

        CheckRarUnpack(header, ref data);
    }

    /// <summary>
    /// <c>version, size (3 bytes), chunk, data</c>: the compressed data of a RAR 2.9 file (or a RAR 2.0 file when bit 0
    /// of <c>version</c> is set). The decoder rejects invalid data with an <see cref="InvalidDataException"/>, or a
    /// <see cref="NotSupportedException"/> for a RarVM program, returns at most the size of the file, allocates little, and
    /// returns the same bytes whatever the size of the reads, the way it reads its input, the size of its window, and its
    /// previous file.
    /// </summary>
    [FuzzTarget("rar29-unpack", MaxLength = 128 * 1024)]
    [FuzzSeedSource(nameof(GetRar29UnpackSeeds))]
    [FuzzDictionary(nameof(RarTokens))]
    internal static void Rar29UnpackTarget(byte version, ReadOnlySpan<byte> data)
    {
        var header = new RarFileHeader
        {
            Format = RarFormatVersion.Rar4,
            UnpackVersion = (version & 1) != 0 ? 20 : 29,
            Method = 3,
            DictionarySize = 0x10000L << ((version >> 1) & 7),
            UnpackedSize = ReadRarSize(ref data),
        };

        CheckRarUnpack(header, ref data);
    }

    /// <summary>
    /// <c>options, operations</c>: writes the literals, the matches and the filters of two files of a solid stream, which are
    /// always valid, and decodes them. The decoder returns the bytes that the operations define, with a window that has the
    /// whole dictionary or not.
    /// </summary>
    [FuzzTarget("rar5-symbols", MaxLength = 4 * 1024)]
    [FuzzSeedSource(nameof(GetRar5SymbolsSeeds))]
    internal static void Rar5SymbolsTarget(byte options, ReadOnlySpan<byte> data)
    {
        const int MaxLength = 2 * 1024 * 1024;
        var dictionarySize = 0x40000L << (options & 3);
        var extendedDistances = (options & 8) != 0;
        var unpacker = new Rar5Unpacker(RarMaxMemoryUsage) { ExtendedDistances = extendedDistances };
        if ((options & 4) != 0)
        {
            unpacker.MaxContiguousDictionarySize = 0x40000;
        }

        var content = new List<byte>();
        long[] distances = [0, 0, 0, 0];
        var lastLength = 0;
        for (var file = 0; file < 2; file++)
        {
            var packed = new Rar5CraftedData(extendedDistances);
            var start = content.Count;
            var filters = new List<RarFilter>();
            var filterEnd = start;
            while (!data.IsEmpty && content.Count - start < MaxLength)
            {
                var operation = FuzzReader.ReadByte(ref data);
                if (operation is 0xFF)
                    break;

                switch (operation & 7)
                {
                    case 0 or 1:
                        int value = FuzzReader.ReadByte(ref data);
                        for (var i = 0; i <= operation >> 3; i++)
                        {
                            packed.Literal((byte)value);
                            content.Add((byte)value);
                            value += value | 1;
                        }

                        break;

                    case 2 or 3 or 4:
                        var number = FuzzReader.ReadByte(ref data) | (FuzzReader.ReadByte(ref data) << 8) | (FuzzReader.ReadByte(ref data) << 16);
                        lastLength = 5 + (FuzzReader.ReadByte(ref data) * 16);
                        if (content.Count > 0)
                        {
                            var distance = (number % Math.Min(content.Count, dictionarySize)) + 1;
                            packed.Match(distance, lastLength);
                            distances = [distance, distances[0], distances[1], distances[2]];
                            Copy(distance, lastLength);
                        }
                        else
                        {
                            lastLength = 0;
                        }

                        break;

                    case 5:
                        packed.RepeatMatch();
                        Copy(distances[0], lastLength);
                        break;

                    case 6:
                        var index = (operation >> 3) & 3;
                        if (distances[index] is not 0)
                        {
                            lastLength = 2 + FuzzReader.ReadByte(ref data);
                            packed.RepeatDistance(index, lastLength);
                            var repeated = distances[index];
                            distances.AsSpan(0, index).CopyTo(distances.AsSpan(1));
                            distances[0] = repeated;
                            Copy(repeated, lastLength);
                        }

                        break;

                    default:
                        if ((operation & 0x80) != 0)
                        {
                            packed.EndBlock(newTables: (operation & 0x40) != 0);
                        }
                        else if (content.Count >= filterEnd)
                        {
                            var filter = new RarFilter
                            {
                                Start = content.Count + (operation >> 5),
                                Length = 1 + (FuzzReader.ReadByte(ref data) * 256) + FuzzReader.ReadByte(ref data),
                                Type = ((operation >> 3) & 3) switch
                                {
                                    0 => RarFilterType.Delta,
                                    1 => RarFilterType.E8,
                                    2 => RarFilterType.E8E9,
                                    _ => RarFilterType.Arm,
                                },
                                Channels = 1u + (operation & 0x60u) / 0x20,
                            };
                            packed.Filter((uint)(operation >> 5), (uint)filter.Length, (operation >> 3) & 3, (int)filter.Channels);
                            filters.Add(filter);
                            filterEnd = (int)filter.Start + filter.Length;
                        }

                        break;
                }
            }

            while (content.Count < filterEnd)
            {
                packed.Literal(1);
                content.Add(1);
            }

            // The matches refer to the data before the filters
            var expected = content.GetRange(start, content.Count - start).ToArray();
            foreach (var filter in filters)
            {
                var buffer = new byte[filter.Length * 2];
                var filterStart = (int)filter.Start - start;
                expected.AsSpan(filterStart, filter.Length).CopyTo(buffer);
                buffer.AsSpan(filter.Apply(buffer, filterStart, rar5: true), filter.Length).CopyTo(expected.AsSpan(filterStart));
            }

            var actual = new byte[expected.Length];
            unpacker.StartFile(new MemoryStream(packed.ToArray(), writable: false), expected.Length, dictionarySize, solid: file > 0);
            var length = 0;
            int read;
            while ((read = unpacker.Read(actual.AsSpan(length))) > 0)
            {
                length += read;
            }

            FuzzAssert.Equal(expected.Length, length, "The decoder does not return the whole file");
            FuzzAssert.True(expected.AsSpan().SequenceEqual(actual), "The decoder returns other bytes than the ones the symbols define");
            unpacker.FinishFile();
            FuzzAssert.True(unpacker.IsFileFinished, "The decoder does not finish the file");
        }

        void Copy(long distance, int length)
        {
            for (var i = 0; i < length; i++)
            {
                content.Add(content[^(int)distance]);
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetRar5SymbolsSeeds()
    {
        yield return ("empty", [0]);
        yield return ("literals", [0, 0xF8, 1, 0xF8, 7]);

        // Literals, matches longer than their distance, repeated matches and distances, then a second file
        yield return ("matches", [0, 0xF8, 1, 2, 3, 0, 0, 255, 5, 3, 200, 1, 0, 10, 6, 40, 14, 3, 5, 0xFF, 2, 9, 9, 0, 20, 5, 6, 1]);
        yield return ("filters", [0, 0x07, 1, 100, 0xF8, 3, 2, 0, 0, 0, 200, 0x0F, 0, 50, 0xF9, 0xE8, 0x17, 0, 60, 0xF8, 0xE9, 0x1F, 0, 100, 0xF8, 0xEB, 0xFF, 0x27, 0, 10, 0xF8, 1]);

        // More data than the window of 256 KiB, and matches with the oldest bytes
        byte[] large = [6, 0xF8, 1, 0xF8, 77, .. Enumerable.Repeat((byte[])[0xF8, 201, 4, 63, 0, 0, 255], 150).SelectMany(item => item), 2, 0xF0, 0xFF, 0x07, 255, 2, 0x55, 0x55, 0x05, 255, 0x87, 5, 0xC7, 5];
        yield return ("history", large);
        yield return ("history-extended", [14, .. large[1..], 0xFF, .. large[1..200]]);
    }

    private static long ReadRarSize(ref ReadOnlySpan<byte> data)
    {
        return (FuzzReader.ReadByte(ref data) | (FuzzReader.ReadByte(ref data) << 8) | (FuzzReader.ReadByte(ref data) << 16)) % (RarMaxOutput + 1);
    }

    private static void CheckRarUnpack(RarFileHeader header, ref ReadOnlySpan<byte> data)
    {
        var chunk = 1 + FuzzReader.ReadByte(ref data);
        var input = data.ToArray();
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var whole = DecodeRar(header, input, header.UnpackedSize is 0 ? 1 : (int)header.UnpackedSize);
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;

        // The content (at most 4 MiB), the windows and the PPMd models that double up to the memory limit, and small objects for each filter
        var maxAllocated = (4 * RarMaxMemoryUsage) + (64L * input.Length);
        FuzzAssert.True(allocated <= maxAllocated, $"The decoder allocates {allocated} bytes for {input.Length} bytes of compressed data");

        CheckRarReuse(header, input, chunk, whole);
        if (whole is null)
            return;

        FuzzAssert.True(whole.Length <= header.UnpackedSize, "The decoder returns more than the size of the file");
        var chunked = DecodeRar(header, input, chunk);
        FuzzAssert.True(chunked is not null, "The decoder fails when the reads are smaller");
        FuzzAssert.True(whole.AsSpan().SequenceEqual(chunked), "The decoder returns other bytes when the reads are smaller");
    }

    /// <summary>
    /// Decodes the data again with a decoder that stopped in the middle of another file, that reads its input
    /// asynchronously by small chunks, and whose window is smaller than the dictionary.
    /// </summary>
    private static void CheckRarReuse(RarFileHeader header, byte[] input, int chunk, byte[]? expected)
    {
        var actual = DecodeRarWithReusedDecoder(header, input, chunk, RarSmallSplitWindowSize, out var isWindowTooSmall);
        if (isWindowTooSmall)
        {
            // Only the window of this check is too small for the filter: the one of the library has the largest filter
            actual = DecodeRarWithReusedDecoder(header, input, chunk, RarFilterSplitWindowSize, out _);
        }

        FuzzAssert.True((expected is null) == (actual is null), "A decoder that is reused does not fail as a new one");
        FuzzAssert.True(expected.AsSpan().SequenceEqual(actual), "A decoder that is reused returns other bytes than a new one");
    }

    private static byte[]? DecodeRarWithReusedDecoder(RarFileHeader header, byte[] input, int chunk, long splitWindowSize, out bool isWindowTooSmall)
    {
        isWindowTooSmall = false;
        var unpacker = RarDecoding.CreateUnpacker(header, RarMaxMemoryUsage);
        unpacker.MaxContiguousDictionarySize = splitWindowSize;
        DecodeRar(unpacker, header, input, chunk, maxOutput: chunk * 100L);
        try
        {
            using var stream = RarDecoding.OpenDecoded(new RarAsyncOnlyStream(input, chunk * 16), header, unpacker, solid: false);
            using var output = new MemoryStream();
            var buffer = new byte[16384];
            while (true)
            {
                // The source completes synchronously
                var read = stream.ReadAsync(buffer).AsTask();
                FuzzAssert.True(read.IsCompleted, "The decoder does not complete an asynchronous read whose source is completed");
                var count = read.GetAwaiter().GetResult();
                if (count is 0)
                    break;

                output.Write(buffer, 0, count);
            }

            return output.ToArray();
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
        {
            isWindowTooSmall = ex.Message is "A filter block of the compressed data is larger than the dictionary.";
            return null;
        }
    }

    private static byte[]? DecodeRar(RarFileHeader header, byte[] input, int chunk) => DecodeRar(RarDecoding.CreateUnpacker(header, RarMaxMemoryUsage), header, input, chunk, long.MaxValue);

    private static byte[]? DecodeRar(RarUnpacker unpacker, RarFileHeader header, byte[] input, int chunk, long maxOutput)
    {
        try
        {
            using var stream = RarDecoding.OpenDecoded(new MemoryStream(input, writable: false), header, unpacker, solid: false);
            using var output = new MemoryStream();
            var buffer = new byte[chunk];
            int read;
            while (output.Length < maxOutput && (read = stream.Read(buffer)) > 0)
            {
                output.Write(buffer, 0, read);
            }

            return output.ToArray();
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
        {
            return null;
        }
    }

    private static ArchiveReaderOptions CreateRarOptions(string? password)
    {
        RarKeyStore.MaxKdfCount = RarMaxKdfCount;
        return new ArchiveReaderOptions { Password = password, MaxMemoryUsage = RarMaxMemoryUsage };
    }

    private static bool IsRarError(Exception ex) => ex is InvalidDataException or ArchivePasswordException or NotSupportedException;

    /// <summary>Reads the entries of an archive with <see cref="RarArchive"/>, or returns <see langword="null"/> when it rejects the archive.</summary>
    private static List<RarEntrySummary>? ReadRarArchive(byte[] data, string? password)
    {
        try
        {
            using var archive = new RarArchive(new MemoryStream(data, writable: false), CreateRarOptions(password));
            _ = archive.Comment;
            var result = new List<RarEntrySummary>();
            var total = 0L;
            foreach (var entry in archive.Entries)
            {
                result.Add(ReadRarEntry(entry, ref total));
            }

            return result;
        }
        catch (Exception ex) when (IsRarError(ex))
        {
            return null;
        }
    }

    /// <summary>Reads an entry; its hash is <see langword="null"/> when its content is not read to its end.</summary>
    private static RarEntrySummary ReadRarEntry(RarArchiveEntry entry, ref long total)
    {
        _ = entry.LastWriteTime;
        _ = entry.Attributes;
        _ = entry.UnixFileMode;
        _ = entry.Crc32;
        _ = entry.Blake2spHash;
        _ = entry.CompressedLength;
        string? hash = null;
        try
        {
            _ = entry.LinkTarget;
            using var stream = entry.Open();
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[16384];
            long length = 0;
            var complete = false;
            while (total < RarMaxOutput)
            {
                var read = stream.Read(buffer);
                if (read is 0)
                {
                    complete = true;
                    break;
                }

                sha.AppendData(buffer, 0, read);
                length += read;
                total += read;
            }

            if (complete)
            {
                // The length of a link of RAR5 is the length of its target, and its content is empty (or the content of its target)
                if (entry.Length >= 0 && entry.HardLinkTarget is null && entry.LinkTarget is null)
                {
                    FuzzAssert.Equal(entry.Length, length, $"The content of the entry '{entry.FullName}' does not have the length of the entry");
                }

                hash = Convert.ToHexString(sha.GetHashAndReset());
            }
        }
        catch (Exception ex) when (IsRarError(ex))
        {
        }

        return new RarEntrySummary(entry.FullName, entry.Length, hash, entry.HardLinkTarget is not null);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetRarArchiveSeeds()
    {
        foreach (var (name, data) in GetRarTestFiles())
        {
            yield return (name, [0, .. data]);
            yield return (name + "-password", [7, .. data]);
            if (name is "generated-rar4-stored.rar")
            {
                // After the signature and the main header, which take 20 bytes
                yield return ("crafted-old-headers", [0, .. data[..20], .. GetRarOldHeaders(), .. data[20..]]);
            }
        }
    }

    /// <summary>The service headers of RAR 1.5-2.x that the archives of the unit tests do not have.</summary>
    private static byte[] GetRarOldHeaders()
    {
        return
        [
            // Extended attributes of OS/2, information of Mac OS, comment, authenticity information, and signature
            .. CreateHeader(0x77, 0x8000, [3, 0, 0, 0, 0x00, 0x01, 0, 3, 0, 0, 0, 20, 0x30, 1, 2, 3, 4]), 1, 2, 3,
            .. CreateHeader(0x77, 0x8000, [3, 0, 0, 0, 0x02, 0x01, 0, .. "TEXTttxt"u8]), 1, 2, 3,
            .. CreateHeader(0x75, 0, [7, 0, 15, 0x30, 1, 2, .. "comment"u8]),
            .. CreateHeader(0x76, 0, [1, 2, 3, 4, 5, 6, 7, 8]),
            .. CreateHeader(0x79, 0, [1, 2, 3, 4, 5, 6, 7, 8]),
        ];

        static byte[] CreateHeader(byte type, ushort flags, byte[] body)
        {
            byte[] header = [0, 0, type, (byte)flags, (byte)(flags >> 8), (byte)(7 + body.Length), 0, .. body];

            // The CRC of a comment does not cover its text
            BinaryPrimitives.WriteUInt16LittleEndian(header, (ushort)Crc32.HashToUInt32(header.AsSpan(2..(type is 0x75 ? 13 : header.Length))));
            return header;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetRarUnpackSeeds(bool rar5)
    {
        // Filters of the unit tests: many small ones, the chained ones of RAR 2.9, and one whose code is long
        if (rar5)
        {
            var filters = new Rar5CraftedData();
            for (var i = 0; i < 3000; i++)
            {
                filters.Filter(0, 10, type: i % 4);
                filters.Literal(0xE8);
                filters.Match(1, 9);
            }

            yield return ("crafted-filters", [0, 0x30, 0x75, 0, 63, .. filters.ToArray()]);
        }
        else
        {
            var chain = new Rar29CraftedData();
            chain.StartLzBlock();
            chain.DeltaFilter(0, 100, channels: 3);
            chain.E8E9Filter(0, 100);
            chain.Literals(Enumerable.Repeat((byte)0x18, 100).ToArray());
            chain.EndLzBlock();
            chain.StartLzBlock();
            chain.DeltaFilterWithPadding(0, 100, channels: 1, codeLength: 60_000);
            chain.Match(100, 100);
            chain.EndFile();
            yield return ("crafted-filters", [0, 200, 0, 0, 63, .. chain.ToArray()]);
        }

        foreach (var (name, data) in GetRarTestFiles())
        {
            List<(string Name, RarFileHeader Header, byte[] Packed)> files = [];
            try
            {
                using var archive = new RarArchive(new MemoryStream(data, writable: false));
                foreach (var entry in archive.Entries)
                {
                    var header = entry.Data.Header;
                    if (entry.IsEncrypted || !entry.Data.IsCompressed || entry.Data.PartCount is not 1 || header.UnpackedSize > RarMaxOutput || entry.IsSolid)
                        continue;

                    var part = entry.Data.GetPart(0);
                    files.Add((entry.FullName, header, data.AsSpan((int)part.Offset, (int)part.Length).ToArray()));
                }
            }
            catch (Exception ex) when (IsRarError(ex))
            {
                continue;
            }

            foreach (var (entryName, header, packed) in files)
            {
                if ((header.Format is RarFormatVersion.Rar5) != rar5)
                    continue;

                var size = (int)header.UnpackedSize;
                byte options;
                if (rar5)
                {
                    options = (byte)(Math.Min(15, Math.Max(0, (int)Math.Log2(header.DictionarySize / 0x20000))) | (header.UnpackVersion is 70 ? 0x80 : 0));
                }
                else if (header.UnpackVersion is 20 or 26)
                {
                    options = 1;
                }
                else if (header.UnpackVersion is 29 or 36)
                {
                    options = 0;
                }
                else
                {
                    continue;
                }

                yield return (name + "-" + entryName.Replace('/', '-'), [options, (byte)size, (byte)(size >> 8), (byte)(size >> 16), 63, .. packed]);
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetRarTestFiles()
    {
        var assembly = typeof(CompressionFuzzTargets).Assembly;
        foreach (var resourceName in assembly.GetManifestResourceNames().Where(name => name.StartsWith(RarTestDataPrefix, StringComparison.Ordinal) && name.EndsWith(".rar", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var stream = FuzzResources.Open(assembly, resourceName);
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            yield return (resourceName[RarTestDataPrefix.Length..], memory.ToArray());
        }
    }

    private sealed record RarEntrySummary(string Name, long Length, string? Hash, bool IsHardLink);

    /// <summary>A stream that refuses synchronous reads, and whose asynchronous reads complete at once with at most <c>maxRead</c> bytes.</summary>
    private sealed class RarAsyncOnlyStream(byte[] data, int maxRead) : Stream
    {
        private int _position;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new InvalidOperationException("The decoder reads its input synchronously.");

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = Math.Min(Math.Min(buffer.Length, maxRead), data.Length - _position);
            data.AsSpan(_position, read).CopyTo(buffer.Span);
            _position += read;
            return new(read);
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>A stream that cannot seek and whose reads return at most <c>maxRead</c> bytes.</summary>
    private sealed class RarShortReadStream(byte[] data, int maxRead) : Stream
    {
        private int _position;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = Math.Min(Math.Min(count, maxRead), data.Length - _position);
            data.AsSpan(_position, read).CopyTo(buffer.AsSpan(offset));
            _position += read;
            return read;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = Math.Min(Math.Min(buffer.Length, maxRead), data.Length - _position);
            data.AsSpan(_position, read).CopyTo(buffer.Span);
            _position += read;
            return ValueTask.FromResult(read);
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
