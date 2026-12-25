using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.IO.Hashing;
using Meziantou.Framework.Compression;
using Meziantou.Framework.Compression.Internals.Filters;
using Meziantou.Framework.Compression.Internals.Lzma;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.CompressionFuzz;

/// <summary>
/// The XZ, .lzma and lzip readers, the raw LZMA and LZMA2 decoders and the BCJ2 decoder reject invalid data with an
/// <see cref="InvalidDataException"/> (a <see cref="NotSupportedException"/> for an XZ filter or option they do not support),
/// and return the same data whether they are read 1 byte at a time from an input read 1 byte at a time, or in large reads.
/// The XZ, .lzma and lzip encoders produce data that the decoders read back unchanged, with or without flushes.
/// </summary>
public static partial class CompressionFuzzTargets
{
    private const string LzmaTestDataPrefix = "TestData/Lzma/";

    // The decoders stop after 64 KiB of output: LZMA can expand a few bytes to gigabytes
    private const int MaxLzmaDecodedLength = 1 << 16;

    private static byte[][] LzmaTokens =>
    FuzzDictionary.Binary([
        "\u00FD7zXZ\u0000", "YZ", "\u0000\u0004", "\u0000\u0001", "\u0000\u0000", "\u0000\u000A", "LZIP", "LZIP\u0001", "]\u0000\u0000\u0080\u0000",
        "!\u0001", "\u0003\u0001", "\u0004\u0000", "\u0005\u0000", "\u0006\u0000", "\u0007\u0000", "\u0008\u0000", "\u0009\u0000", "\u000A\u0000", "\u000B\u0000",
        "\u00FF\u00FF\u00FF\u00FF\u00FF\u00FF\u00FF\u00FF", "\u00E0", "\u00C0", "\u0080", "\u0001", "\u0002", "\u00E8", "\u00E9", "\u000F\u0080",
    ]);

    private static IEnumerable<(string Name, byte[] Data)> GetLzmaFileXzSeeds()
    {
        foreach (var seed in GetLzmaFileSeeds(".xz"))
        {
            yield return seed;
        }

        // Blocks with their sizes, which several threads can decompress
        var text = "XZ blocks are independent. "u8.ToArray();
        using var output = new MemoryStream();
        using (var stream = new XzStream(output, new XzCompressionOptions { Preset = 0, BlockSize = 60, MaxDegreeOfParallelism = 2, Check = XzCheck.Crc32 }, leaveOpen: true))
        {
            stream.Write(Repeat(text, 10));
        }

        yield return ("blocks-with-sizes", output.ToArray());
    }

    private static IEnumerable<(string Name, byte[] Data)> GetLzmaFileLzmaSeeds() => GetLzmaFileSeeds(".lzma");

    private static IEnumerable<(string Name, byte[] Data)> GetLzmaFileLzSeeds() => GetLzmaFileSeeds(".lz");

    /// <summary><c>data</c>: an XZ file.</summary>
    [FuzzTarget("xz-decode")]
    [FuzzSeedSource(nameof(GetLzmaFileXzSeeds))]
    [FuzzDictionary(nameof(LzmaTokens))]
    internal static void XzDecodeTarget(ReadOnlySpan<byte> data) => CheckXz(data.ToArray());

    /// <summary><c>data</c>: an XZ file whose CRC32 of the headers, of the index and of the footer are replaced by the correct ones, so that the fuzzer reaches the code after them.</summary>
    [FuzzTarget("xz-decode-valid-crc")]
    [FuzzSeedSource(nameof(GetLzmaFileXzSeeds))]
    [FuzzDictionary(nameof(LzmaTokens))]
    internal static void XzDecodeValidCrcTarget(ReadOnlySpan<byte> data)
    {
        var input = data.ToArray();
        RepairXz(input);
        CheckXz(input);
    }

    private static void RepairXz(Span<byte> data)
    {
        if (data.Length < 2 * XzFormat.StreamHeaderSize)
            return;

        XzFormat.HeaderMagic.CopyTo(data);
        WriteCrc(data[6..8], data[8..]);
        var position = XzFormat.StreamHeaderSize;
        var blockHeaderSize = data[position] == 0 ? 0 : XzBlockHeader.GetSize(data[position]);
        if (blockHeaderSize > 0 && blockHeaderSize <= data.Length - position)
        {
            WriteCrc(data.Slice(position, blockHeaderSize - 4), data[(position + blockHeaderSize - 4)..]);
        }

        var footer = data[^XzFormat.StreamFooterSize..];
        XzFormat.FooterMagic.CopyTo(footer[10..]);
        WriteCrc(footer[4..10], footer);
        var indexSize = (BinaryPrimitives.ReadUInt32LittleEndian(footer[4..]) + 1L) * 4;
        var indexStart = data.Length - XzFormat.StreamFooterSize - indexSize;
        if (indexSize >= 8 && indexStart >= XzFormat.StreamHeaderSize)
        {
            var index = data.Slice((int)indexStart, (int)indexSize);
            WriteCrc(index[..^4], index[^4..]);
        }

        static void WriteCrc(ReadOnlySpan<byte> source, Span<byte> destination) => BinaryPrimitives.WriteUInt32LittleEndian(destination, Crc32.HashToUInt32(source));
    }

    private static void CheckXz(byte[] input)
    {
        CheckDecoders(input, stream => new XzStream(stream, CompressionMode.Decompress), "XzStream");

        // The blocks that declare their sizes are decompressed by the thread pool. The limit keeps the fuzzer from allocating the sizes the data declare.
        var expected = Decode(_ => new XzStream(new MemoryStream(input), CompressionMode.Decompress), inputChunkSize: 0, readSize: 1000);
        var options = new XzDecompressionOptions { MaxDegreeOfParallelism = 3, MaxMemoryUsage = 16 * 1024 * 1024 };
        var parallel = Decode(chunk => new XzStream(new ChunkedReadStream(input, chunk), options), inputChunkSize: 100, readSize: 1000);
        if (parallel.Error?.Message.Contains("maximum memory usage", StringComparison.Ordinal) is not true)
        {
            Compare(expected, parallel, "XzStream with several threads");
        }

        if (expected.Error is null && expected.Output.Length < MaxLzmaDecodedLength)
        {
            CheckSeek(input, expected.Output);
        }
        else
        {
            // The index may be valid, and the data corrupt: only the exceptions are checked
            Decode(_ => new XzStream(new MemoryStream(input), new XzDecompressionOptions { EnableSeeking = true }), inputChunkSize: 0, readSize: 1000);
        }
    }

    /// <summary>Reads valid XZ data at several positions: the data must be the ones of a sequential read.</summary>
    private static void CheckSeek(byte[] input, byte[] expected)
    {
        using var stream = new XzStream(new MemoryStream(input), new XzDecompressionOptions { EnableSeeking = true });
        FuzzAssert.Equal(expected.Length, stream.Length, "The length of the index is not the one of the data");
        var buffer = new byte[(expected.Length / 3) + 1];
        for (var i = 0; i < 8; i++)
        {
            var position = (int)(expected.Length * (i * 5L % 8) / 8);
            stream.Position = position;
            var count = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            FuzzAssert.Equal(Math.Min(buffer.Length, expected.Length - position), count, "A read after a seek returns another length");
            FuzzAssert.True(expected.AsSpan(position, count).SequenceEqual(buffer.AsSpan(0, count)), "A read after a seek returns other data");
        }
    }

    /// <summary><c>data</c>: a .lzma file.</summary>
    [FuzzTarget("lzma-decode")]
    [FuzzSeedSource(nameof(GetLzmaFileLzmaSeeds))]
    [FuzzDictionary(nameof(LzmaTokens))]
    internal static void LzmaDecodeTarget(ReadOnlySpan<byte> data)
    {
        var input = data.ToArray();
        CheckDecoders(input, stream => new LzmaStream(stream, CompressionMode.Decompress), "LzmaStream");
        CheckDecoders(input, stream => new LzmaStream(stream, new LzmaDecompressionOptions { ThrowOnTrailingData = true }), "LzmaStream without trailing data");
    }

    /// <summary><c>data</c>: an lzip file.</summary>
    [FuzzTarget("lzip-decode")]
    [FuzzSeedSource(nameof(GetLzmaFileLzSeeds))]
    [FuzzDictionary(nameof(LzmaTokens))]
    internal static void LZipDecodeTarget(ReadOnlySpan<byte> data)
    {
        var input = data.ToArray();
        CheckDecoders(input, stream => new LZipStream(stream, CompressionMode.Decompress), "LZipStream");
    }

    /// <summary>
    /// <c>mode, ...</c>: with an even mode, raw LZMA data: the 5 bytes of the properties, the length of the output (2 bytes,
    /// little-endian, 0xFFFF for an unknown length that ends with the end marker), then the data. With an odd mode, LZMA2
    /// data: the dictionary property, then the data.
    /// </summary>
    [FuzzTarget("lzma-raw-decode")]
    [FuzzSeedSource(nameof(GetLzmaRawSeeds))]
    [FuzzDictionary(nameof(LzmaTokens))]
    internal static void LzmaRawDecodeTarget(byte mode, ReadOnlySpan<byte> data)
    {
        if ((mode & 1) == 0)
        {
            if (data.Length < 7)
                return;

            var properties = data[..5].ToArray();
            var length = BinaryPrimitives.ReadUInt16LittleEndian(data[5..]);
            var outputLength = length == 0xFFFF ? -1 : length;
            var input = data[7..].ToArray();
            CheckDecoders(input, stream => new LzmaDecoderStream(stream, properties, outputLength, leaveOpen: false), "LzmaDecoderStream");
        }
        else
        {
            var property = FuzzReader.ReadByte(ref data);
            var input = data.ToArray();
            CheckDecoders(input, stream => new Lzma2DecoderStream(stream, property, leaveOpen: false), "Lzma2DecoderStream");
        }
    }

    /// <summary>
    /// <c>main length (2 bytes), call length, jump length, output length (2 bytes, 0xFFFF for unknown), main, call, jump,
    /// range coder</c>: the four streams of BCJ2 (the lengths are little-endian, and are truncated to the data).
    /// </summary>
    [FuzzTarget("bcj2-decode")]
    [FuzzSeedSource(nameof(GetBcj2Seeds))]
    [FuzzDictionary(nameof(LzmaTokens))]
    internal static void Bcj2DecodeTarget(ReadOnlySpan<byte> data)
    {
        if (data.Length < 6)
            return;

        var mainLength = Math.Min(BinaryPrimitives.ReadUInt16LittleEndian(data), data.Length - 6);
        var callLength = Math.Min(data[2], data.Length - 6 - mainLength);
        var jumpLength = Math.Min(data[3], data.Length - 6 - mainLength - callLength);
        var length = BinaryPrimitives.ReadUInt16LittleEndian(data[4..]);
        var outputLength = length == 0xFFFF ? -1 : length;
        var streams = data[6..].ToArray();
        var main = streams[..mainLength];
        var call = streams.AsSpan(mainLength, callLength).ToArray();
        var jump = streams.AsSpan(mainLength + callLength, jumpLength).ToArray();
        var rangeCoder = streams[(mainLength + callLength + jumpLength)..];

        var expected = Decode(chunk => new Bcj2DecoderStream(new ChunkedReadStream(main, chunk), new ChunkedReadStream(call, chunk), new ChunkedReadStream(jump, chunk), new ChunkedReadStream(rangeCoder, chunk), outputLength, leaveOpen: false), inputChunkSize: int.MaxValue, readSize: 1 << 16);
        var actual = Decode(chunk => new Bcj2DecoderStream(new ChunkedReadStream(main, chunk), new ChunkedReadStream(call, chunk), new ChunkedReadStream(jump, chunk), new ChunkedReadStream(rangeCoder, chunk), outputLength, leaveOpen: false), inputChunkSize: 1, readSize: 1);
        Compare(expected, actual, "Bcj2DecoderStream");
        var asynchronous = Decode(chunk => new Bcj2DecoderStream(new ChunkedReadStream(main, chunk) { AsyncOnly = true }, new ChunkedReadStream(call, chunk) { AsyncOnly = true }, new ChunkedReadStream(jump, chunk) { AsyncOnly = true }, new ChunkedReadStream(rangeCoder, chunk) { AsyncOnly = true }, outputLength, leaveOpen: false), inputChunkSize: 10, readSize: 100, isAsync: true);
        Compare(expected, asynchronous, "Bcj2DecoderStream (asynchronous)");
        if (expected.Error is null && outputLength >= 0)
        {
            FuzzAssert.Equal(outputLength, expected.Output.Length, "Bcj2DecoderStream does not return the declared length");
        }
    }

    /// <summary>
    /// <c>part, data</c>: x86 code encoded with BCJ2. The decoder returns it, the encoder writes the same streams when the input
    /// is written by parts of <c>1 + part</c> bytes, and it only moves the addresses between the streams.
    /// </summary>
    [FuzzTarget("bcj2-roundtrip")]
    [FuzzSeedSource(nameof(GetBcj2RoundTripSeeds))]
    [FuzzDictionary(nameof(LzmaTokens))]
    internal static void Bcj2RoundTripTarget(byte part, ReadOnlySpan<byte> data)
    {
        var input = data.ToArray();
        var expected = Encode(input.Length);
        var actual = Encode(1 + part);
        for (var i = 0; i < expected.Length; i++)
        {
            FuzzAssert.True(expected[i].AsSpan().SequenceEqual(actual[i]), "Bcj2EncoderStream does not write the same data when the input is written in parts");
        }

        FuzzAssert.Equal(input.Length, expected[0].Length + expected[1].Length + expected[2].Length, "Bcj2EncoderStream does not keep the length of the data");
        using var decoder = new Bcj2DecoderStream(new MemoryStream(expected[0]), new MemoryStream(expected[1]), new MemoryStream(expected[2]), new MemoryStream(expected[3]), input.Length, leaveOpen: false);
        using var output = new MemoryStream();
        decoder.CopyTo(output);
        FuzzAssert.True(input.AsSpan().SequenceEqual(output.ToArray()), "Bcj2DecoderStream does not return the data of the encoder");

        // The main stream, the calls, the jumps, and the range-coded bits
        byte[][] Encode(int partLength)
        {
            MemoryStream[] streams = [new(), new(), new(), new()];
            using (var encoder = new Bcj2EncoderStream(streams[0], streams[1], streams[2], streams[3]))
            {
                for (var i = 0; i < input.Length; i += partLength)
                {
                    encoder.Write(input.AsSpan(i, Math.Min(partLength, input.Length - i)));
                }
            }

            return [.. streams.Select(stream => stream.ToArray())];
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetBcj2RoundTripSeeds()
    {
        yield return ("empty", [0]);
        yield return ("instructions", [2, 0xE8, 0x00, 0x01, 0x00, 0x00, 0xE9, 0xFB, 0xFF, 0xFF, 0xFF, 0x0F, 0x84, 0x00, 0x20, 0x00, 0x00, 0x90]);
        yield return ("limits", [0, 0xE8, 0x00, 0x00, 0x00, 0x04, 0xE8, 0xFF, 0xFF, 0xFF, 0x03, 0xE9, 0x00, 0x00, 0x00, 0xFC, 0xE9, 0xFF, 0xFF, 0xFF, 0xFB]);
        yield return ("nested", [7, 0x0F, 0xE8, 0x0F, 0x80, 0x0F, 0x00, 0x0F, 0x8F, 0xE8, 0xE8, 0xE8, 0x00, 0x00, 0x00, 0x00]);
        yield return ("truncated-call", [1, 0x90, 0xE8, 0x00, 0x00, 0x00]);
        yield return ("last-byte", [0, 0x90, 0x90, 0xE8]);
    }

    /// <summary><c>preset, options, data</c>: XZ compression with a check and a block size from <c>options</c>.</summary>
    [FuzzTarget("xz-roundtrip", MaxLength = 8 * 1024)]
    [FuzzSeedSource(nameof(GetRoundTripSeeds))]
    [FuzzDictionary(nameof(LzmaTokens))]
    internal static void XzRoundTripTarget(byte presetByte, byte options, ReadOnlySpan<byte> data)
    {
        var preset = presetByte % 10;
        var compressionOptions = new XzCompressionOptions
        {
            Preset = preset,
            Check = (XzCheck)(options & 3),
            BlockSize = (options >> 2) & 7,
            Extreme = (options & 0x20) != 0,
            DictionarySize = (options & 0x40) != 0 ? 4096 : null,
            MaxDegreeOfParallelism = (options & 0x80) != 0 ? 4 : 1,
        };
        compressionOptions.BlockSize *= 1000;
        CheckRoundTrip(data.ToArray(), stream => new XzStream(stream, compressionOptions, leaveOpen: true), stream => new XzStream(stream, CompressionMode.Decompress), "XzStream");
    }

    /// <summary><c>preset, options, data</c>: .lzma compression with lc, lp and pb from <c>options</c>.</summary>
    [FuzzTarget("lzma-roundtrip", MaxLength = 8 * 1024)]
    [FuzzSeedSource(nameof(GetRoundTripSeeds))]
    [FuzzDictionary(nameof(LzmaTokens))]
    internal static void LzmaRoundTripTarget(byte presetByte, byte options, ReadOnlySpan<byte> data)
    {
        var preset = presetByte % 10;
        var compressionOptions = new LzmaCompressionOptions
        {
            Preset = preset,
            LiteralContextBits = options % 9,
            LiteralPositionBits = (options / 9) % 5,
            PositionBits = (options / 45) % 5,
            DictionarySize = (options & 0x80) != 0 ? 4096 : null,
        };
        CheckRoundTrip(data.ToArray(), stream => new LzmaStream(stream, compressionOptions, leaveOpen: true), stream => new LzmaStream(stream, CompressionMode.Decompress), "LzmaStream");
    }

    /// <summary><c>options, nice length, depth, repeat, data</c>: LZMA2 compression with each parser and match finder, of data that can be larger than the dictionary.</summary>
    [FuzzTarget("lzma-encoder-settings")]
    [FuzzSeedSource(nameof(GetLzmaEncoderSettingsSeeds))]
    [FuzzDictionary(nameof(LzmaTokens))]
    internal static void LzmaEncoderSettingsTarget(byte options, byte niceLength, byte depth, byte repeatByte, ReadOnlySpan<byte> data)
    {
        var repeat = 1 + (repeatByte % 16);
        var settings = new LzmaEncoderSettings
        {
            DictionarySize = LzmaConstants.MinDictionarySize,
            Mode = (options & 1) != 0 ? LzmaEncoderMode.Normal : LzmaEncoderMode.Fast,
            MatchFinder = (LzmaMatchFinderKind)((options >> 1) % 3),
            NiceLength = 5 + niceLength,
            Depth = depth,
        };

        var input = Repeat(data, repeat);
        var dictionaryProperty = LzmaConstants.GetLzma2DictionaryProperty((uint)settings.DictionarySize);
        CheckRoundTrip(input, stream => new Lzma2EncoderStream(stream, settings, leaveOpen: true), stream => new Lzma2DecoderStream(stream, dictionaryProperty, leaveOpen: true), "Lzma2EncoderStream");
    }

    /// <summary>
    /// <c>options, nice length, depth, block size, repeat, data</c>: LZMA2 compression of blocks on several threads, with the matches of
    /// the binary tree found on another thread. The output is the one of each block encoded on its own on the calling thread.
    /// </summary>
    [FuzzTarget("lzma2-parallel")]
    [FuzzSeedSource(nameof(GetLzma2ParallelSeeds))]
    [FuzzDictionary(nameof(LzmaTokens))]
    internal static void Lzma2ParallelTarget(byte options, byte niceLength, byte depth, byte blockSizeByte, byte repeatByte, ReadOnlySpan<byte> data)
    {
        var blockSize = 64 + (blockSizeByte * 64);
        var repeat = 1 + (repeatByte % 16);
        var settings = new LzmaEncoderSettings
        {
            DictionarySize = LzmaConstants.MinDictionarySize << ((options >> 2) & 1),
            Mode = (options & 1) != 0 ? LzmaEncoderMode.Normal : LzmaEncoderMode.Fast,
            MatchFinder = (options & 1) != 0 ? LzmaMatchFinderKind.BinaryTree4 : LzmaMatchFinderKind.HashChain5,
            NiceLength = 5 + niceLength,
            Depth = depth,
        };
        var input = Repeat(data, repeat);

        // At most 32 blocks, to keep each input fast
        blockSize = Math.Max(blockSize, (input.Length + 31) / 32);
        using var expected = new MemoryStream();
        for (var i = 0; i < input.Length; i += blockSize)
        {
            using var block = new MemoryStream();
            using (var encoder = new Lzma2EncoderStream(block, settings, leaveOpen: true))
            {
                encoder.Write(input, i, Math.Min(blockSize, input.Length - i));
            }

            expected.Write(block.GetBuffer(), 0, (int)block.Length - 1);
        }

        expected.WriteByte(0);

        // With 8 threads, several ones find the matches of a block
        var threads = (options & 2) != 0 ? 8 : 2;
        using var output = new MemoryStream();
        using (var encoder = new Lzma2ParallelEncoderStream(output, settings, blockSize, threads, leaveOpen: true, minMatchFinderThreadLength: 1))
        {
            encoder.Write(input);
        }

        FuzzAssert.True(expected.ToArray().AsSpan().SequenceEqual(output.ToArray()), "Lzma2ParallelEncoderStream does not write the blocks that Lzma2EncoderStream writes");
        output.Position = 0;
        using var decoder = new Lzma2DecoderStream(output, LzmaConstants.GetLzma2DictionaryProperty((uint)settings.DictionarySize), leaveOpen: true);
        using var result = new MemoryStream();
        decoder.CopyTo(result);
        FuzzAssert.True(input.AsSpan().SequenceEqual(result.ToArray()), "Lzma2ParallelEncoderStream does not decompress the data it compressed");
    }

    /// <summary><c>preset, options, data</c>: lzip compression with a member size from <c>options</c>.</summary>
    [FuzzTarget("lzip-roundtrip", MaxLength = 8 * 1024)]
    [FuzzSeedSource(nameof(GetRoundTripSeeds))]
    [FuzzDictionary(nameof(LzmaTokens))]
    internal static void LZipRoundTripTarget(byte presetByte, byte options, ReadOnlySpan<byte> data)
    {
        var preset = presetByte % 10;
        var compressionOptions = new LZipCompressionOptions
        {
            Preset = preset,
            MemberSize = (options & 7) * 500,
            DictionarySize = (options & 0x80) != 0 ? 5000 : null,
        };
        CheckRoundTrip(data.ToArray(), stream => new LZipStream(stream, compressionOptions, leaveOpen: true), stream => new LZipStream(stream, CompressionMode.Decompress), "LZipStream");
    }

    /// <summary>
    /// <c>format, preset, options, operations</c>: XZ (with filters or several threads from <c>options</c>), .lzma or lzip
    /// compression of low-entropy data, with flushes (see <see cref="ReadOperations"/>). The data written before the last flush
    /// of an XZ stream can be decompressed.
    /// </summary>
    [FuzzTarget("compressor-flush")]
    [FuzzSeedSource(nameof(GetCompressorFlushSeeds))]
    internal static void CompressorFlushTarget(byte format, byte presetByte, byte options, ReadOnlySpan<byte> data)
    {
        var preset = presetByte % 10;
        var (input, flushPositions) = ReadOperations(data);
        int? dictionarySize = (options & 1) != 0 ? 4096 : null;
        switch (format % 3)
        {
            case 0:
                var xzOptions = new XzCompressionOptions
                {
                    Preset = preset,
                    Extreme = (options & 2) != 0,
                    DictionarySize = dictionarySize,
                    MaxDegreeOfParallelism = (options & 4) != 0 ? 3 : 1,
                    BlockSize = (options & 8) != 0 ? 1000 : 0,
                    Filters = (options >> 4) switch
                    {
                        0 => [XzFilter.X86],
                        1 => [XzFilter.Arm],
                        2 => [XzFilter.ArmThumb],
                        3 => [XzFilter.Arm64],
                        4 => [XzFilter.PowerPC],
                        5 => [XzFilter.IA64],
                        6 => [XzFilter.Sparc],
                        7 => [XzFilter.RiscV],
                        8 => [XzFilter.Delta(1 + presetByte)],
                        9 => [XzFilter.Delta(2), XzFilter.Arm64, XzFilter.X86],
                        _ => [],
                    },
                };
                CheckFlushes(input, flushPositions, stream => new XzStream(stream, xzOptions, leaveOpen: true), stream => stream.Flush(), stream => new XzStream(stream, CompressionMode.Decompress), canDecodeFlushedData: true, "XzStream");
                break;

            case 1:
                var lzmaOptions = new LzmaCompressionOptions { Preset = preset, Extreme = (options & 2) != 0, DictionarySize = dictionarySize };
                CheckFlushes(input, flushPositions, stream => new LzmaStream(stream, lzmaOptions, leaveOpen: true), stream => stream.Flush(), stream => new LzmaStream(stream, CompressionMode.Decompress), canDecodeFlushedData: false, "LzmaStream");
                break;

            default:
                var lzipOptions = new LZipCompressionOptions { Preset = preset, DictionarySize = dictionarySize, MemberSize = (options >> 4) * 300 };
                CheckFlushes(input, flushPositions, stream => new LZipStream(stream, lzipOptions, leaveOpen: true), stream => stream.Flush(), stream => new LZipStream(stream, CompressionMode.Decompress), canDecodeFlushedData: false, "LZipStream");
                break;
        }
    }

    /// <summary><c>options, nice length, depth, operations</c>: LZMA2 compression of low-entropy data with flushes (see <see cref="ReadOperations"/>), with each parser and match finder.</summary>
    [FuzzTarget("lzma2-flush")]
    [FuzzSeedSource(nameof(GetLzma2FlushSeeds))]
    internal static void Lzma2FlushTarget(byte options, byte niceLength, byte depth, ReadOnlySpan<byte> data)
    {
        var (input, flushPositions) = ReadOperations(data);
        var settings = new LzmaEncoderSettings
        {
            DictionarySize = (options & 8) != 0 ? 1 << 20 : LzmaConstants.MinDictionarySize,
            Mode = (options & 1) != 0 ? LzmaEncoderMode.Normal : LzmaEncoderMode.Fast,
            MatchFinder = (LzmaMatchFinderKind)((options >> 1) % 3),
            NiceLength = 5 + niceLength,
            Depth = depth,
        };
        var dictionaryProperty = LzmaConstants.GetLzma2DictionaryProperty((uint)settings.DictionarySize);
        CheckFlushes(input, flushPositions, stream => new Lzma2EncoderStream(stream, settings, leaveOpen: true), stream => ((Lzma2EncoderStream)stream).FlushChunk(), stream => new Lzma2DecoderStream(stream, dictionaryProperty, leaveOpen: true), canDecodeFlushedData: true, "Lzma2EncoderStream");
    }

    /// <summary>
    /// Reads operations that write data. The first byte of an operation has its length (6 bits), whether to flush after it
    /// (0x40), and its kind: a copy of previous data, whose distance is the next byte (0x80), or bytes that each give 8 values
    /// among 2. The data have many repetitions, so the match finders have many candidates with long common prefixes.
    /// </summary>
    private static (byte[] Data, List<int> FlushPositions) ReadOperations(ReadOnlySpan<byte> data)
    {
        const int MaxDataLength = 1 << 16;
        var result = new List<byte>();
        var flushPositions = new List<int>();
        while (!data.IsEmpty && result.Count < MaxDataLength)
        {
            var operation = FuzzReader.ReadByte(ref data);
            var length = 1 + (operation & 0x3F);
            if ((operation & 0x80) != 0)
            {
                var distance = 1 + FuzzReader.ReadByte(ref data);
                for (var i = 0; i < length * 4; i++)
                {
                    result.Add(distance <= result.Count ? result[^distance] : (byte)'a');
                }
            }
            else
            {
                for (var i = 0; i < Math.Min(length, 8) && !data.IsEmpty; i++)
                {
                    var bits = FuzzReader.ReadByte(ref data);
                    for (var bit = 7; bit >= 0; bit--)
                    {
                        result.Add((byte)('a' + ((bits >> bit) & 1)));
                    }
                }
            }

            if ((operation & 0x40) != 0)
            {
                flushPositions.Add(result.Count);
            }
        }

        return ([.. result], flushPositions);
    }

    private static void CheckFlushes(byte[] input, List<int> flushPositions, Func<Stream, Stream> createEncoder, Action<Stream> flush, Func<Stream, Stream> createDecoder, bool canDecodeFlushedData, string name)
    {
        using var output = new MemoryStream();
        byte[] flushed = [];
        using (var encoder = createEncoder(output))
        {
            var position = 0;
            foreach (var flushPosition in flushPositions)
            {
                encoder.Write(input, position, flushPosition - position);
                flush(encoder);
                position = flushPosition;
            }

            flushed = output.ToArray();
            encoder.Write(input, position, input.Length - position);
        }

        if (canDecodeFlushedData && flushPositions.Count > 0)
        {
            using var partialDecoder = createDecoder(new MemoryStream(flushed));
            var partial = new byte[flushPositions[^1]];
            partialDecoder.ReadExactly(partial);
            FuzzAssert.True(input.AsSpan(0, partial.Length).SequenceEqual(partial), $"{name} does not decompress the data written before a flush");
        }

        output.Position = 0;
        using var decoder = createDecoder(output);
        using var result = new MemoryStream();
        decoder.CopyTo(result);
        FuzzAssert.True(input.AsSpan().SequenceEqual(result.ToArray()), $"{name} does not decompress the data it compressed with flushes");
    }

    /// <summary>Repeats the data. Each copy differs from the previous one, so that the matches are not all at the same distance.</summary>
    private static byte[] Repeat(ReadOnlySpan<byte> data, int repeat)
    {
        var result = new byte[data.Length * repeat];
        for (var i = 0; i < repeat; i++)
        {
            var copy = result.AsSpan(i * data.Length, data.Length);
            data.CopyTo(copy);
            if (!copy.IsEmpty)
            {
                copy[i * 31 % copy.Length] ^= (byte)i;
            }
        }

        return result;
    }

    private static void CheckRoundTrip(byte[] data, Func<Stream, Stream> createEncoder, Func<Stream, Stream> createDecoder, string name)
    {
        using var output = new MemoryStream();
        using (var encoder = createEncoder(output))
        {
            // Writes of various sizes
            var position = 0;
            var size = 1;
            while (position < data.Length)
            {
                var count = Math.Min(size, data.Length - position);
                encoder.Write(data, position, count);
                position += count;
                size = (size * 3) + 1;
            }
        }

        output.Position = 0;
        using var decoder = createDecoder(output);
        using var result = new MemoryStream();
        decoder.CopyTo(result);
        FuzzAssert.True(data.AsSpan().SequenceEqual(result.ToArray()), $"{name} does not decompress the data it compressed");
    }

    /// <summary>Decodes with large reads, with 1-byte reads of an input read 1 byte at a time, and asynchronously from an input that cannot be read synchronously: the results must agree.</summary>
    private static void CheckDecoders(byte[] input, Func<Stream, Stream> createDecoder, string name)
    {
        var expected = Decode(chunk => createDecoder(new ChunkedReadStream(input, chunk)), inputChunkSize: int.MaxValue, readSize: 1 << 16);
        var actual = Decode(chunk => createDecoder(new ChunkedReadStream(input, chunk)), inputChunkSize: 1, readSize: 1);
        Compare(expected, actual, name);

        var asynchronous = Decode(chunk => createDecoder(new ChunkedReadStream(input, chunk) { AsyncOnly = true }), inputChunkSize: 100, readSize: 1000, isAsync: true);
        Compare(expected, asynchronous, name + " (asynchronous)");
    }

    private static void Compare(DecodeResult expected, DecodeResult actual, string name)
    {
        var common = Math.Min(expected.Output.Length, actual.Output.Length);
        FuzzAssert.True(expected.Output.AsSpan(0, common).SequenceEqual(actual.Output.AsSpan(0, common)), $"{name} returns other data with 1-byte reads");
        if (expected.Output.Length >= MaxLzmaDecodedLength || actual.Output.Length >= MaxLzmaDecodedLength)
            return;

        FuzzAssert.Equal(expected.Error?.GetType(), actual.Error?.GetType(), $"{name} does not fail the same way with 1-byte reads: {expected.Error?.Message} / {actual.Error?.Message}");
        if (expected.Error is null)
        {
            FuzzAssert.Equal(expected.Output.Length, actual.Output.Length, $"{name} returns another length with 1-byte reads");
        }
    }

    private static DecodeResult Decode(Func<int, Stream> createDecoder, int inputChunkSize, int readSize, bool isAsync = false)
    {
        using var output = new MemoryStream();
        try
        {
            using var decoder = createDecoder(inputChunkSize);
            var buffer = new byte[readSize];
            while (output.Length < MaxLzmaDecodedLength)
            {
                var count = (int)Math.Min(buffer.Length, MaxLzmaDecodedLength - output.Length);
                var read = isAsync ? decoder.ReadAsync(buffer, 0, count).GetAwaiter().GetResult() : decoder.Read(buffer, 0, count);
                if (read == 0)
                    break;

                output.Write(buffer, 0, read);
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
        {
            return new DecodeResult(output.ToArray(), ex);
        }

        return new DecodeResult(output.ToArray(), Error: null);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetLzmaFileSeeds(string extension)
    {
        foreach (var (name, data) in GetLzmaTestFiles())
        {
            if (name.EndsWith(extension, StringComparison.Ordinal))
                yield return (name, data);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetLzmaRawSeeds()
    {
        var files = GetLzmaTestFiles().ToDictionary(file => file.Name, file => file.Data, StringComparer.Ordinal);

        // The packed streams of the 7z archives (see TestData/Lzma/README.md)
        var lzma = files["7z-lzma.7z"];
        yield return ("7z-lzma", [0, 0x5D, 0x00, 0x20, 0x00, 0x00, 0x2F, 0x18, .. lzma.AsSpan(32, 1382)]);
        var lzma2 = files["7z-lzma2.7z"];
        yield return ("7z-lzma2", [1, 0x02, .. lzma2.AsSpan(32, 1389)]);

        // The LZMA data of the .lzma file made by xz, which ends with an end marker
        var alone = files["lzma-unknown-size.lzma"];
        yield return ("lzma-end-marker", [0, .. alone.AsSpan(0, 5), 0xFF, 0xFF, .. alone.AsSpan(13)]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetBcj2Seeds()
    {
        var archive = GetLzmaTestFiles().Single(file => file.Name == "7z-bcj2.7z").Data;
        byte[] properties = [0x5D, 0x00, 0x10, 0x00, 0x00];
        var main = DecodeLzma(archive.AsSpan(32, 2004), properties, 2396);
        var call = DecodeLzma(archive.AsSpan(2047, 15), properties, 12);
        var jump = DecodeLzma(archive.AsSpan(2062, 25), properties, 24);
        var rangeCoder = archive.AsSpan(2036, 11);
        var header = new byte[6];
        BinaryPrimitives.WriteUInt16LittleEndian(header, (ushort)main.Length);
        header[2] = (byte)call.Length;
        header[3] = (byte)jump.Length;
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), 2432);
        yield return ("7z-bcj2", [.. header, .. main, .. call, .. jump, .. rangeCoder]);
        yield return ("no-call", [3, 0, 0, 0, 3, 0, 0xE8, 1, 2, 0, 0, 0, 0, 0]);

        // Instructions after a run of 40 bytes, a Jcc after two 0F, a jump, and a 0F on the last byte
        byte[] jccMain = [.. Enumerable.Repeat((byte)0x90, 40), 0x0F, 0x0F, 0x85, 1, 2, 3, 4, 0x90, 0xE9, 5, 6, 7, 8, .. Enumerable.Repeat((byte)0x90, 20), 0x0F];
        yield return ("jcc", [(byte)jccMain.Length, 0, 0, 8, 0xFF, 0xFF, .. jccMain, 0, 0, 0, 0x30, 0, 0, 0, 0x40, 0, 0x80, 0, 0, 0, 0x40, 0x40]);

        static byte[] DecodeLzma(ReadOnlySpan<byte> data, byte[] properties, int length)
        {
            using var decoder = new LzmaDecoderStream(new MemoryStream(data.ToArray()), properties, length, leaveOpen: false);
            using var output = new MemoryStream();
            decoder.CopyTo(output);
            return output.ToArray();
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetLzmaEncoderSettingsSeeds()
    {
        var binary = GetLzmaTestFiles().Single(file => file.Name == "filter-input.bin").Data;
        for (byte options = 0; options < 6; options++)
        {
            yield return ("binary-" + options.ToString(CultureInfo.InvariantCulture), [options, 27, 0, 15, .. binary]);
            yield return ("text-" + options.ToString(CultureInfo.InvariantCulture), [options, 255, 16, 9, .. "LZMA2 splits the data in chunks. "u8]);
            yield return ("zeros-" + options.ToString(CultureInfo.InvariantCulture), [options, 0, 1, 3, .. new byte[3000]]);
        }
    }

    private static IEnumerable<(string Name, byte[] Operations)> GetFlushOperations()
    {
        // abbbbbabaabbbbbb, a flush, then abbbbabbababbbbb
        yield return ("not-sorted", [0x41, 0x7D, 0x3F, 0x01, 0x7B, 0x5F]);
        yield return ("one-flush", [0x07, 0x55, 0x12, 0xFF, 0x00, 0x7F, 0x80, 0x33, 0x01, 0xC3, 0x07, 0x02, 0x55, 0x12, 0xFE]);
        yield return ("only-flushes", [0x40, 0x40, 0x40]);
        yield return ("empty", []);

        var random = new byte[600];
        var state = 1u;
        for (var i = 0; i < random.Length; i++)
        {
            state = (state * 1103515245) + 12345;
            random[i] = (byte)(state >> 16);
        }

        yield return ("random", random);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetLzma2FlushSeeds()
    {
        foreach (var (name, operations) in GetFlushOperations())
        {
            for (byte options = 0; options < 6; options++)
            {
                yield return (name + "-" + options.ToString(CultureInfo.InvariantCulture), [options, 59, 0, .. operations]);
            }

            yield return (name + "-large-dictionary", [13, 255, 16, .. operations]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetCompressorFlushSeeds()
    {
        foreach (var (name, operations) in GetFlushOperations())
        {
            yield return (name + "-xz-1", [0, 1, 0xF1, .. operations]);
            yield return (name + "-xz-4-blocks", [0, 4, 0xF8, .. operations]);
            yield return (name + "-xz-6", [0, 6, 0xF1, .. operations]);
            yield return (name + "-xz-6-parallel", [0, 6, 0xFD, .. operations]);
            yield return (name + "-xz-6-arm64", [0, 6, 0x31, .. operations]);
            yield return (name + "-xz-3-delta", [0, 3, 0x81, .. operations]);
            yield return (name + "-xz-9-filters", [0, 9, 0x9F, .. operations]);
            yield return (name + "-lzma", [1, 6, 0x01, .. operations]);
            yield return (name + "-lzip", [2, 6, 0x21, .. operations]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetLzma2ParallelSeeds()
    {
        var binary = GetLzmaTestFiles().Single(file => file.Name == "filter-input.bin").Data;
        for (byte options = 0; options < 8; options++)
        {
            yield return ("binary-" + options.ToString(CultureInfo.InvariantCulture), [options, 27, 0, 40, 15, .. binary]);
            yield return ("text-" + options.ToString(CultureInfo.InvariantCulture), [options, 255, 16, 0, 9, .. "LZMA2 splits the data in chunks. "u8]);
            yield return ("zeros-" + options.ToString(CultureInfo.InvariantCulture), [options, 0, 1, 255, 3, .. new byte[3000]]);
        }

        yield return ("empty", [1, 27, 0, 0, 0]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetRoundTripSeeds()
    {
        // The .txt files are not embedded: the input of the filters is binary data with text at its end
        var binary = GetLzmaTestFiles().Single(file => file.Name == "filter-input.bin").Data;
        var text = "LZMA uses a dictionary, a range coder, and an optimal parser. LZMA2 splits the data in chunks. "u8.ToArray();
        yield return ("empty", [6, 0]);
        yield return ("one-byte", [0, 0, (byte)'a']);
        yield return ("text-preset-6", [6, 0x05, .. text]);
        yield return ("text-preset-1", [1, 0x9A, .. text]);
        yield return ("text-preset-9", [9, 0x6E, .. text, .. text]);
        yield return ("binary-preset-4", [4, 0x1F, .. binary]);
        yield return ("zeros", [3, 0x0B, .. new byte[5000]]);
        yield return ("parallel", [5, 0xC5, .. binary]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetLzmaTestFiles()
    {
        var assembly = typeof(CompressionFuzzTargets).Assembly;
        foreach (var resourceName in assembly.GetManifestResourceNames().Where(name => name.StartsWith(LzmaTestDataPrefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var stream = FuzzResources.Open(assembly, resourceName);
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            yield return (resourceName[LzmaTestDataPrefix.Length..], memory.ToArray());
        }
    }

    private sealed record DecodeResult(byte[] Output, Exception? Error);

    /// <summary>A read-only stream whose reads return at most <c>chunkSize</c> bytes.</summary>
    private sealed class ChunkedReadStream(byte[] data, int chunkSize) : Stream
    {
        private int _position;

        /// <summary>Gets or sets a value indicating whether the synchronous reads throw.</summary>
        public bool AsyncOnly { get; set; }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (AsyncOnly)
                throw new InvalidOperationException("Synchronous operations are disallowed.");

            return ReadData(buffer);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => new(ReadData(buffer.Span));

        private int ReadData(Span<byte> buffer)
        {
            var count = Math.Min(Math.Min(buffer.Length, chunkSize), data.Length - _position);
            data.AsSpan(_position, count).CopyTo(buffer);
            _position += count;
            return count;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
