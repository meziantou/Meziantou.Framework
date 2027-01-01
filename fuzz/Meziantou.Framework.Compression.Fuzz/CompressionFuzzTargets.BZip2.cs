using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using Meziantou.Framework.Compression;
using Meziantou.Framework.Compression.Internals.BZip2;
using Meziantou.Framework.Compression.Internals.Deflate;
using Meziantou.Framework.Compression.Internals.Deflate64;
using Meziantou.Framework.Compression.Internals.ZipLegacy;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.CompressionFuzz;

// The targets of the streams of BZip2, Unix compress (.Z), Deflate, Deflate64 and the legacy zip methods (shrink, reduce, implode)
public static partial class CompressionFuzzTargets
{
    private const string BZip2TestDataPrefix = "TestData/";

    // A small input can expand a lot (a bzip2 block of 45 bytes gives up to 45 MB): the targets read at most this length
    private const int MaxDecodedLength = 1 << 20;

    // A decoder that reads 1 byte at a time reads at most this length
    private const int MaxOneByteDecodedLength = 1 << 16;

    // The magic numbers of bzip2: the header, the start of the blocks (31 41 59 26 53 59), the ASCII start of the end of the
    // stream (17 72 45 38 50). The dictionaries are UTF-8: the bytes from 0x80 cannot be tokens.
    private static string[] BZip2Tokens => ["BZh9", "BZh1", "1AY&SY", "\u0017rE8P", "\u0000\u0000\u0000\u0000"];

    private static string[] UnixCompressTokens => ["\u001F", "\u0010", "\u000C", "\u0000\u0001"];

    private static string[] DeflateTokens => ["\u0001\u0000\u0000", "\u0003", "\u0005", "\u0000\u0000"];

    /// <summary>
    /// <c>data</c>: bzip2 data. The decoder rejects invalid data with an <see cref="InvalidDataException"/>, and returns the same
    /// bytes when it is read 1 byte at a time.
    /// </summary>
    [FuzzTarget("bzip2-decode")]
    [FuzzSeedSource(nameof(GetBZip2Seeds))]
    [FuzzDictionary(nameof(BZip2Tokens))]
    internal static void BZip2DecodeTarget(ReadOnlySpan<byte> data)
    {
        var bytes = data.ToArray();
        CheckDecoder(stream => new BZip2Stream(stream, CompressionMode.Decompress), bytes, "bzip2");
    }

    /// <summary>
    /// <c>options, data</c>: the encoder compresses the data with blocks of <c>1 + options % 9</c> hundreds of kB (randomized
    /// when bit 4 of <c>options</c> is set, or else with 3 passes when bit 5 is set), and the decoder returns the data. The encoder writes the same data whether the
    /// input is written at once or in 2 parts.
    /// </summary>
    [FuzzTarget("bzip2-roundtrip")]
    [FuzzSeedSource(nameof(GetBZip2RoundTripSeeds))]
    [FuzzDictionary(nameof(BZip2Tokens))]
    internal static void BZip2RoundTripTarget(byte options, ReadOnlySpan<byte> data)
    {
        var randomize = (options & 0x10) is not 0;
        var passes = !randomize && (options & 0x20) is not 0 ? 3 : 1;
        using var compressed = new MemoryStream();
        using (var encoder = new BZip2EncoderStream(compressed, 1 + (options % 9), leaveOpen: true, randomize, passes))
        {
            // Write in 2 parts, to cross the boundary of the writes
            var half = data.Length / 2;
            encoder.Write(data[..half]);
            encoder.Write(data[half..]);
        }

        using var compressedAtOnce = new MemoryStream();
        using (var encoder = new BZip2EncoderStream(compressedAtOnce, 1 + (options % 9), leaveOpen: true, randomize, passes))
        {
            encoder.Write(data);
        }

        FuzzAssert.True(compressed.GetBuffer().AsSpan(0, (int)compressed.Length).SequenceEqual(compressedAtOnce.GetBuffer().AsSpan(0, (int)compressedAtOnce.Length)), "The bzip2 encoder does not write the same data when the input is written in 2 parts");

        compressed.Position = 0;
        using var decoder = new BZip2Stream(compressed, CompressionMode.Decompress);
        var output = ReadAll(decoder, 81920, int.MaxValue, out _);
        FuzzAssert.True(data.SequenceEqual(output), "The bzip2 decoder does not return the data of the encoder");
    }

    /// <summary>
    /// <c>options, seed, data</c>: the data, repeated to fill several blocks of 100 kB when bit 4 of <c>options</c> is set, are
    /// written with writes of random sizes, and with flushes between them. The bits 0-1 of <c>options</c> are the number of
    /// threads minus 1, the bits 2-3 the number of passes minus 1, and bit 5 writes asynchronously. The compressed data are the
    /// same as with one write on one thread, and give the data back; what is written at each flush is the start of them.
    /// </summary>
    [FuzzTarget("bzip2-writes", MaxLength = 8 * 1024)]
    [FuzzSeedSource(nameof(GetBZip2WritesSeeds))]
    [FuzzDictionary(nameof(BZip2Tokens))]
    internal static void BZip2WritesTarget(byte options, byte seed, ReadOnlySpan<byte> data)
    {
        var threads = 1 + (options & 3);
        var passes = 1 + ((options >> 2) & 3);
        var isAsync = (options & 0x20) is not 0;
        var input = data.ToArray();
        if ((options & 0x10) is not 0 && input.Length > 0)
        {
            // Each copy differs from the previous one, so that the blocks are not periodic
            var repeated = new byte[130_000];
            for (var i = 0; i < repeated.Length; i++)
            {
                repeated[i] = (byte)(input[i % input.Length] + (i / input.Length));
            }

            input = repeated;
        }

        using var expected = new MemoryStream();
        using (var encoder = new BZip2EncoderStream(expected, 1, leaveOpen: true, passes: passes))
        {
            encoder.Write(input);
        }

        // The public stream has one pass
        using var actual = new MemoryStream();
        var flushedLength = 0L;
        using (Stream stream = passes is 1
            ? new BZip2Stream(actual, new BZip2CompressionOptions { BlockSize = 1, MaxDegreeOfParallelism = threads }, leaveOpen: true)
            : new BZip2EncoderStream(actual, 1, leaveOpen: true, passes: passes, maxDegreeOfParallelism: threads))
        {
            WriteInParts(stream, input, seed, isAsync, () => flushedLength = actual.Length);
        }

        var compressed = actual.ToArray();
        FuzzAssert.True(expected.ToArray().AsSpan().SequenceEqual(compressed), "The bzip2 encoder does not write the same data with several writes, flushes, or threads");
        FuzzAssert.True(flushedLength <= compressed.Length, "A flush wrote more than the compressed data");

        using var decoder = new BZip2Stream(new MemoryStream(compressed), CompressionMode.Decompress);
        var output = ReadAll(decoder, 81920, int.MaxValue, out _);
        FuzzAssert.True(input.AsSpan().SequenceEqual(output), "The bzip2 decoder does not return the data of the encoder");
    }

    /// <summary>Writes the data with writes of random sizes (some are empty), and flushes the stream after some of them.</summary>
    private static void WriteInParts(Stream stream, byte[] data, int seed, bool isAsync, Action? flushed = null)
    {
        var state = ((uint)seed * 0x9E3779B9) | 1;
        var offset = 0;
        while (offset < data.Length)
        {
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;

            // From 0 bytes to about the size of the data
            var maximum = 1 + (data.Length >> (int)((state >> 8) % 8));
            var length = Math.Min((int)((state >> 12) % (uint)maximum), data.Length - offset);
            if (isAsync)
            {
                stream.WriteAsync(data, offset, length).GetAwaiter().GetResult();
            }
            else
            {
                stream.Write(data, offset, length);
            }

            offset += length;
            if ((state & 3) is 0)
            {
                if (isAsync)
                {
                    stream.FlushAsync().GetAwaiter().GetResult();
                }
                else
                {
                    stream.Flush();
                }

                flushed?.Invoke();
            }
        }
    }

    /// <summary>
    /// <c>data</c>: .Z data. The decoder rejects invalid data with an <see cref="InvalidDataException"/>, and returns the same
    /// bytes when it is read 1 byte at a time.
    /// </summary>
    [FuzzTarget("unix-compress-decode", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetUnixCompressSeeds))]
    [FuzzDictionary(nameof(UnixCompressTokens))]
    internal static void UnixCompressDecodeTarget(ReadOnlySpan<byte> data)
    {
        var bytes = data.ToArray();
        CheckDecoder(stream => new UnixCompressStream(stream), bytes, "compress");
    }

    /// <summary>
    /// <c>options, data</c>: raw Deflate64 data (Deflate when bit 0 of <c>options</c> is set). The decoder rejects invalid data
    /// with an <see cref="InvalidDataException"/>, and returns the same bytes when it is read 1 byte at a time. At the end of
    /// the data, the input it did not consume is the end of the input. The Deflate data it decodes are the data that
    /// <see cref="DeflateStream"/> decodes, when it decodes them.
    /// </summary>
    [FuzzTarget("deflate64-decode")]
    [FuzzSeedSource(nameof(GetDeflate64Seeds))]
    [FuzzDictionary(nameof(DeflateTokens))]
    internal static void Deflate64DecodeTarget(byte deflate64Byte, ReadOnlySpan<byte> data)
    {
        var deflate64 = (deflate64Byte & 1) is 0;
        var bytes = data.ToArray();
        CheckDecoder(stream => new Deflate64DecoderStream(stream, deflate64, leaveOpen: false), bytes, "deflate");

        using var decoder = new Deflate64DecoderStream(new MemoryStream(bytes), deflate64, leaveOpen: false);
        var output = ReadAll(decoder, 81920, MaxDecodedLength, out var error);
        if (error is not null || !decoder.IsCompleted)
            return;

        FuzzAssert.True(bytes.AsSpan().EndsWith(decoder.GetUnconsumedInput().Span), "The unconsumed input is not the end of the input");
        if (deflate64)
            return;

        byte[]? reference;
        try
        {
            // DeflateStream rejects the incomplete Huffman codes that the decoder accepts, which ReadAll reports as an error
            // (fuzz regression: an incomplete code of the literals and lengths)
            using var deflate = new DeflateStream(new MemoryStream(bytes), CompressionMode.Decompress);
            reference = ReadAll(deflate, 81920, MaxDecodedLength + 1, out var referenceError);
            if (referenceError is not null)
            {
                reference = null;
            }
        }
        catch (InvalidDataException)
        {
            reference = null;
        }

        if (reference is not null)
        {
            FuzzAssert.True(reference.AsSpan().SequenceEqual(output), "The Deflate decoder does not return what DeflateStream decodes");
        }
    }

    /// <summary>
    /// <c>options, nice length, depth, repeat, unit, data</c>: Deflate compression with the parameters of a level of 7-Zip (bits 0-1
    /// of <c>options</c>: 1 to 3), or with the ones of the input (bit 4: a segment can continue the block of the previous one), Deflate64 compression (bit 5), and the first choice of literals (bit 6). The data is repeated, so that it can be larger than the window.
    /// <see cref="DeflateStream"/> (for Deflate) and the decoder of the library return the data. The encoder writes the same data whether the
    /// input is written at once or in parts, it is never much larger than the input, and continuing the blocks does not make it larger.
    /// </summary>
    [FuzzTarget("deflate-roundtrip", MaxLength = 8 * 1024)]
    [FuzzSeedSource(nameof(GetDeflateRoundTripSeeds))]
    [FuzzDictionary(nameof(DeflateTokens))]
    internal static void DeflateRoundTripTarget(byte options, byte niceLength, byte depth, byte repeatByte, byte splitUnit, ReadOnlySpan<byte> data)
    {
        var deflate64 = (options & 0x20) is not 0;
        var repeat = 1 + (repeatByte % 64);
        var settings = (options & 3) is not 0 and var level
            ? DeflateEncoderSettings.FromSevenZipLevel(3 + (2 * level))
            : new DeflateEncoderSettings
            {
                NiceLength = DeflateConstants.MinMatchLength + niceLength,
                Depth = depth,
                SplitPasses = (options >> 2) & 1,
                SplitUnitLength = 1 << (10 + (splitUnit % 8)),
                BlockPasses = 1 + ((options >> 3) & 1),
                ContinueBlocks = (options & 0x10) is not 0,
            };
        settings = settings with { TryLiterals = (options & 0x40) is not 0 };

        // Each copy differs from the previous one, so that the matches are not all at the same distance
        var input = new byte[Math.Min(data.Length * repeat, 1 << 19)];
        for (var i = 0; i < input.Length; i++)
        {
            var copy = i / data.Length;
            input[i] = (byte)(data[i % data.Length] ^ (i % data.Length == copy * 31 % data.Length ? copy : 0));
        }

        using var compressed = new MemoryStream();
        using (var encoder = new DeflateEncoderStream(compressed, settings, leaveOpen: true, deflate64))
        {
            encoder.Write(input);
        }

        using var compressedInParts = new MemoryStream();
        using (var encoder = new DeflateEncoderStream(compressedInParts, settings, leaveOpen: true, deflate64))
        {
            var part = input.Length / 3;
            encoder.Write(input, 0, part);
            encoder.Write(input, part, part);
            encoder.Write(input, part * 2, input.Length - (part * 2));
        }

        var encoded = compressed.ToArray();
        FuzzAssert.True(encoded.AsSpan().SequenceEqual(compressedInParts.ToArray()), "The Deflate encoder does not write the same data when the input is written in parts");

        // At worst, a stored block (5 bytes) per 65,535 bytes of each block, whose length is at least the one of a part of the split
        FuzzAssert.True(encoded.Length <= input.Length + 16 + (input.Length / 100), "The Deflate data is too large");

        if (settings.ContinueBlocks)
        {
            // The alignment of the stored blocks can differ
            using var separateBlocks = new MemoryStream();
            using (var encoder = new DeflateEncoderStream(separateBlocks, settings with { ContinueBlocks = false }, leaveOpen: true, deflate64))
            {
                encoder.Write(input);
            }

            FuzzAssert.True(encoded.Length <= separateBlocks.Length + 4, "The Deflate data is larger when the blocks are continued");
        }

        if (!deflate64)
        {
            using var decoder = new DeflateStream(new MemoryStream(encoded), CompressionMode.Decompress);
            var output = ReadAll(decoder, 81920, int.MaxValue, out var error);
            FuzzAssert.True(error is null && input.AsSpan().SequenceEqual(output), "DeflateStream does not return the data of the encoder");
        }

        using (var decoder = new Deflate64DecoderStream(new MemoryStream(encoded), deflate64, leaveOpen: false))
        {
            var output = ReadAll(decoder, 81920, int.MaxValue, out var error);
            FuzzAssert.True(error is null && input.AsSpan().SequenceEqual(output), "The Deflate decoder does not return the data of the encoder");
            FuzzAssert.True(decoder.IsCompleted && decoder.GetUnconsumedInput().IsEmpty, "The Deflate data has no end, or has data after its end");
        }
    }

    /// <summary>
    /// <c>method, length (2 bytes, little-endian), data</c>: the data of a legacy zip method and the length of the output.
    /// <c>method % 9</c> is shrink (0), reduce with the factors 1 to 4 (1 to 4), or implode (5 to 8: bit 0 for the window
    /// of 8 KiB, bit 1 for the literal tree). The decoder rejects invalid data with an <see cref="InvalidDataException"/>,
    /// returns at most the length, and returns the same bytes when it is read 1 byte at a time.
    /// </summary>
    [FuzzTarget("zip-legacy-decode", MaxLength = 8 * 1024)]
    [FuzzSeedSource(nameof(GetZipLegacySeeds))]
    internal static void ZipLegacyDecodeTarget(byte methodByte, byte lengthByte1, byte lengthByte2, ReadOnlySpan<byte> data)
    {
        var method = methodByte % 9;
        var length = lengthByte1 | (lengthByte2 << 8);
        var bytes = data.ToArray();
        CheckDecoder(stream => method switch
        {
            0 => new ZipShrinkDecoderStream(stream, length, leaveOpen: false),
            <= 4 => new ZipReduceDecoderStream(stream, method, length, leaveOpen: false),
            _ => new ZipImplodeDecoderStream(stream, largeWindow: ((method - 5) & 1) is not 0, literalTree: ((method - 5) & 2) is not 0, length, leaveOpen: false),
        }, bytes, "zip legacy", length, checkAsynchronousReads: false);
    }

    /// <summary>
    /// Decodes with large reads, with reads of 1 byte, and with asynchronous reads of an input that returns a few bytes at a time:
    /// the outputs must agree, and so must the errors when the reads reach the end.
    /// </summary>
    private static void CheckDecoder(Func<Stream, Stream> create, byte[] data, string name, int? expectedLength = null, bool checkAsynchronousReads = true)
    {
        byte[] expected;
        Exception? expectedError;
        using (var decoder = create(new MemoryStream(data)))
        {
            expected = ReadAll(decoder, 81920, MaxDecodedLength, out expectedError);
        }

        if (expectedLength is { } length && expectedError is null)
        {
            FuzzAssert.Equal(length, expected.Length, $"The {name} decoder does not return the length of the output");
        }

        using (var decoder = create(new MemoryStream(data)))
        {
            var actual = ReadAll(decoder, 1, MaxOneByteDecodedLength, out var actualError);
            CheckSameOutput(expected, expectedError, actual, actualError, MaxOneByteDecodedLength, name, "it is read 1 byte at a time");
        }

        if (!checkAsynchronousReads)
            return;

        using (var input = new AsynchronousInput(data))
        using (var decoder = create(input))
        {
            var actual = ReadAll(decoder, 1000, MaxOneByteDecodedLength, out var actualError, isAsync: true);
            CheckSameOutput(expected, expectedError, actual, actualError, MaxOneByteDecodedLength, name, "it is read asynchronously");
        }
    }

    private static void CheckSameOutput(byte[] expected, Exception? expectedError, byte[] actual, Exception? actualError, int maxActualLength, string name, string condition)
    {
        var common = Math.Min(expected.Length, actual.Length);
        FuzzAssert.True(expected.AsSpan(0, common).SequenceEqual(actual.AsSpan(0, common)), $"The {name} decoder returns other bytes when {condition}");
        // A read that fails loses the bytes it decoded: the lengths are compared when both reads succeed
        if (expected.Length < MaxDecodedLength && actual.Length < maxActualLength)
        {
            FuzzAssert.Equal(expectedError is null, actualError is null, $"The {name} decoder rejects the data in one case only, when {condition}: {expectedError?.Message} / {actualError?.Message}");
            if (expectedError is null)
            {
                FuzzAssert.Equal(expected.Length, actual.Length, $"The {name} decoder returns another length when {condition}");
            }
        }
    }

    /// <summary>Reads at most <paramref name="maxLength"/> bytes; an <see cref="InvalidDataException"/> stops the read.</summary>
    private static byte[] ReadAll(Stream stream, int readSize, int maxLength, out Exception? error, bool isAsync = false)
    {
        using var output = new MemoryStream();
        var buffer = new byte[readSize];
        error = null;
        try
        {
            while (output.Length < maxLength)
            {
                var count = (int)Math.Min(readSize, maxLength - output.Length);
                var read = isAsync ? stream.ReadAsync(buffer, 0, count).GetAwaiter().GetResult() : stream.Read(buffer, 0, count);
                if (read is 0)
                    break;

                output.Write(buffer, 0, read);
            }
        }
        catch (InvalidDataException ex)
        {
            error = ex;
        }

        return output.ToArray();
    }

    private static IEnumerable<(string Name, byte[] Data)> GetBZip2Seeds() => GetCompressionTestFiles("BZip2/", ".bz2").Select(file => (file.Name, file.Data));

    private static IEnumerable<(string Name, byte[] Data)> GetBZip2RoundTripSeeds()
    {
        yield return ("empty", [8]);
        yield return ("runs-passes", [0x20, .. Enumerable.Range(0, 60).SelectMany(i => Enumerable.Repeat((byte)i, i))]);
        yield return ("runs", [0x10, .. Enumerable.Repeat((byte)'a', 300), .. "abcabcabc"u8, .. Enumerable.Repeat((byte)0, 5)]);
        foreach (var (name, data) in GetCompressionTestFiles("BZip2/", ".bz2"))
        {
            yield return (name, [0, .. data]);
            yield return (name + "-passes", [0x20, .. data]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetBZip2WritesSeeds()
    {
        yield return ("empty", [0, 0]);
        yield return ("runs", [0x05, 1, .. Enumerable.Repeat((byte)'a', 300), .. "abcabcabc"u8, .. Enumerable.Repeat((byte)0, 5)]);
        yield return ("blocks", [0x10, 2, .. "Hello, bzip2! Hello, blocks!"u8]);
        yield return ("blocks-threads", [0x13, 3, .. "Hello, bzip2! Hello, blocks!"u8]);
        yield return ("blocks-threads-async", [0x33, 4, .. "Hello, bzip2! Hello, blocks!"u8]);
        yield return ("blocks-threads-passes", [0x1F, 5, .. Enumerable.Range(0, 300).Select(i => (byte)(i * i >> 3))]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetUnixCompressSeeds() => GetCompressionTestFiles("UnixCompress/", ".Z").Select(file => (file.Name, file.Data));

    private static IEnumerable<(string Name, byte[] Data)> GetDeflateRoundTripSeeds()
    {
        yield return ("empty", [1, 0, 0, 0, 0]);
        for (byte level = 1; level <= 3; level++)
        {
            var name = (3 + (2 * level)).ToString(CultureInfo.InvariantCulture);
            yield return ("text-" + name, [level, 0, 0, 0, 0, .. "hello hello hello, Deflate, Deflate64, Deflate."u8]);
            yield return ("repeat-" + name, [level, 0, 0, 63, 0, .. Enumerable.Range(0, 5000).Select(i => (byte)(i * i >> 5))]);
            yield return ("zeros-" + name, [level, 0, 0, 40, 0, .. new byte[1000]]);
            yield return ("deflate64-repeat-" + name, [(byte)(level | 0x20), 0, 0, 63, 0, .. Enumerable.Range(0, 5000).Select(i => (byte)(i * i >> 5))]);
            yield return ("deflate64-zeros-" + name, [(byte)(level | 0x20), 0, 0, 40, 0, .. new byte[1000]]);
        }

        // Compressed data, which is stored, then the same data with the shortest and the longest searches
        foreach (var (name, data) in GetCompressionTestFiles("BZip2/", ".bz2"))
        {
            yield return (name, [1, 0, 0, 0, 0, .. data]);
            yield return (name + "-fast", [0, 0, 1, 9, 0, .. data]);
            yield return (name + "-slow", [0x1C, 255, 255, 9, 7, .. data]);
            yield return (name + "-deflate64", [0x3C, 255, 255, 9, 7, .. data]);
        }

        // Noise whose literals are smaller than its matches, and text whose matches are kept
        byte[] noise = [.. Enumerable.Range(0, 5000).Select(i => (byte)((((uint)i * 2654435761u) >> 29) + (((uint)i * 2246822519u) >> 29)))];
        yield return ("literals-noise", [0x5C, 255, 128, 3, 1, .. noise]);
        yield return ("literals-noise-9", [0x43, 0, 0, 3, 0, .. noise]);
        yield return ("literals-text", [0x5C, 255, 128, 9, 1, .. "hello hello hello, Deflate, Deflate64, Deflate."u8]);
        yield return ("literals-deflate64", [0x7C, 255, 128, 3, 1, .. noise]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetDeflate64Seeds()
    {
        foreach (var (name, entry) in GetZipEntries())
        {
            if (entry.Method is 9)
            {
                yield return (name, [0, .. entry.Data]);
            }
        }

        // A fixed Huffman block of Deflate64: 'a', the length code 285 with 16 extra bits (997), the distance 1
        yield return ("deflate64-length285", [0, 0x4B, 0x1C, 0x2D, 0x1F, 0x00, 0x00]);

        byte[] text = [.. "Deflate64 decodes Deflate too: Deflate, Deflate64, Deflate, Deflate64."u8];
        using var output = new MemoryStream();
        using (var deflate = new DeflateStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            deflate.Write(text);
        }

        yield return ("deflate", [1, .. output.ToArray(), .. "trailing"u8]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetZipLegacySeeds()
    {
        foreach (var (name, entry) in GetZipEntries())
        {
            byte? method = entry.Method switch
            {
                1 => 0,
                6 => (byte)(5 + ((entry.Flags & 2) is not 0 ? 1 : 0) + ((entry.Flags & 4) is not 0 ? 2 : 0)),
                _ => null,
            };

            if (method is { } value && entry.UncompressedSize <= ushort.MaxValue)
            {
                yield return (name, [value, (byte)entry.UncompressedSize, (byte)(entry.UncompressedSize >> 8), .. entry.Data]);
            }
        }

        // Reduce (factor 1): empty follower sets (256 times 6 bits of 0), then the literals 'a', 'b', 'c'
        yield return ("reduce", [1, 3, 0, .. new byte[192], (byte)'a', (byte)'b', (byte)'c']);
    }

    /// <summary>The entries of the zip files of the test data, from their local headers.</summary>
    private static IEnumerable<(string Name, (int Method, int Flags, int UncompressedSize, byte[] Data) Entry)> GetZipEntries()
    {
        foreach (var (fileName, data) in GetCompressionTestFiles("ZipLegacy/", ".zip").Concat(GetCompressionTestFiles("ZipLegacy/", ".ZIP")))
        {
            var offset = 0;
            var index = 0;
            while (offset + 30 <= data.Length && BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset)) is 0x04034B50)
            {
                var header = data.AsSpan(offset, 30);
                var flags = BinaryPrimitives.ReadUInt16LittleEndian(header[6..]);
                var method = BinaryPrimitives.ReadUInt16LittleEndian(header[8..]);
                var compressedSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(header[18..]);
                var uncompressedSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(header[22..]);
                var start = offset + 30 + BinaryPrimitives.ReadUInt16LittleEndian(header[26..]) + BinaryPrimitives.ReadUInt16LittleEndian(header[28..]);
                yield return ($"{fileName}-{index++}", (method, flags, uncompressedSize, data.AsSpan(start, compressedSize).ToArray()));
                offset = start + compressedSize;
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetCompressionTestFiles(string folder, string extension)
    {
        var assembly = typeof(CompressionFuzzTargets).Assembly;
        var prefix = BZip2TestDataPrefix + folder;
        foreach (var resourceName in assembly.GetManifestResourceNames().Order(StringComparer.Ordinal))
        {
            // The separator of the folders is that of the operating system that built the project
            var name = resourceName.Replace('\\', '/');
            if (!name.StartsWith(prefix, StringComparison.Ordinal) || !name.EndsWith(extension, StringComparison.Ordinal))
                continue;

            using var stream = FuzzResources.Open(assembly, resourceName);
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            yield return (name[BZip2TestDataPrefix.Length..].Replace('/', '-'), memory.ToArray());
        }
    }

    /// <summary>An input that can only be read asynchronously, 1 to 7 bytes at a time.</summary>
    private sealed class AsynchronousInput(byte[] data) : Stream
    {
        private int _position;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var count = Math.Min(Math.Min(buffer.Length, 1 + (_position % 7)), data.Length - _position);
            data.AsMemory(_position, count).CopyTo(buffer);
            _position += count;
            return new(count);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => throw new InvalidOperationException("The decoder reads the input synchronously");

        public override void Flush() => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
