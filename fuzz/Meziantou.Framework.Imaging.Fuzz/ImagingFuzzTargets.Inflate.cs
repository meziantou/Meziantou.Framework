using System.Buffers;
using System.IO.Compression;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.Imaging.Fuzz;

/// <summary>
/// The managed DEFLATE decoder of the PNG, OpenEXR and TIFF codecs (<see cref="DeflateInflater"/>): the zlib datastreams
/// of <see cref="ZLibStream"/> at every level decompress to their data, whole or pushed in pieces, and on arbitrary
/// input it agrees with the zlib-ng decoder of the base class library: the same result, the same bytes, the same end.
/// </summary>
public static partial class ImagingFuzzTargets
{
    private const int InflateOutputLimit = 1 << 20;
    private const int InflateGuardLength = 64;
    private const byte InflateGuardByte = 0xCD;

    private static byte[][] InflateTokens =>
    FuzzDictionary.Binary([
        "x\u0001", "x^", "x\u009C", "xÚ", "\u0003\0", "\u0001\0\0ÿÿ", "\0\0ÿÿ", "\u0004", "\u0005", "í",
        "ÿ", "\0", "ÿÿÿÿ",
    ]);

    /// <summary>The input is a byte of zlib level (0 to 9), a byte of piece size (1 to 256) and the data.</summary>
    [FuzzTarget("imaging-inflate-round-trip")]
    [FuzzSeedSource(nameof(GetInflateSeeds))]
    [FuzzDictionary(nameof(InflateTokens))]
    internal static void InflateRoundTripTarget(byte levelByte, byte pieceSizeByte, ReadOnlySpan<byte> data)
    {
        var level = levelByte % 10;
        var pieceSize = 1 + pieceSizeByte;
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, new ZLibCompressionOptions { CompressionLevel = level }, leaveOpen: true))
        {
            zlib.Write(data);
        }

        var input = compressed.ToArray();
        if (input.Length == 0)
            return;

        // The output is followed by guard bytes: the decoder never writes after it
        var inflater = new DeflateInflater();
        var guarded = new byte[data.Length + InflateGuardLength];
        guarded.AsSpan(data.Length).Fill(InflateGuardByte);
        var output = guarded.AsSpan(0, data.Length);
        var status = inflater.DecompressZlib(input, output, out var consumed, out var written);
        FuzzAssert.True(status == InflateStatus.Done, "The zlib datastream of ZLibStream does not decompress");
        FuzzAssert.True(consumed == input.Length && written == data.Length, "The zlib datastream does not end where ZLibStream ends it");
        FuzzAssert.True(output.SequenceEqual(data), "The decompressed bytes differ from the data");
        FuzzAssert.True(guarded.AsSpan(data.Length).IndexOfAnyExcept(InflateGuardByte) < 0, "The decoder writes after the output");

        // One byte short of the output: the decoder fills it and reports that the data goes on
        if (data.Length > 0)
        {
            status = inflater.DecompressZlib(input, output[..^1], out _, out written);
            FuzzAssert.True(status == InflateStatus.DestinationTooSmall && written == data.Length - 1, "A short output is not reported as too small");
            FuzzAssert.True(output[..written].SequenceEqual(data[..written]), "The bytes of a short output differ from the data");
        }

        // Truncated: never a complete datastream
        status = inflater.DecompressZlib(input.AsSpan(0, input.Length - 1), output, out _, out _);
        FuzzAssert.True(status != InflateStatus.Done, "A truncated zlib datastream decompresses");

        // The deflate data pushed in pieces into a window that is smaller than the data
        var inflated = InflateInPieces(input.AsSpan(2, input.Length - 6), pieceSize, out status);
        FuzzAssert.True(status == InflateStatus.Done, "The deflate data pushed in pieces does not decompress");
        FuzzAssert.True(inflated.AsSpan().SequenceEqual(data), "The bytes decompressed in pieces differ from the data");
    }

    /// <summary>
    /// The input is a byte of options (bit 0: raw deflate data instead of a zlib datastream; bits 1-7: the piece size
    /// of the streaming decoder, 1 to 128) and the datastream.
    /// </summary>
    [FuzzTarget("imaging-inflate-agreement")]
    [FuzzSeedSource(nameof(GetInflateAgreementSeeds))]
    [FuzzDictionary(nameof(InflateTokens))]
    internal static void InflateAgreementTarget(byte options, ReadOnlySpan<byte> data)
    {
        var raw = (options & 1) != 0;
        var pieceSize = 1 + (options >> 1);
        var expected = new byte[InflateOutputLimit];
        var actual = new byte[InflateOutputLimit];
        var inflater = new DeflateInflater();
        InflateStatus status;
        int consumed;
        int written;
        if (raw)
        {
            inflater.Reset();
            consumed = 0;
            written = 0;
            status = inflater.Decode(data, ref consumed, actual, ref written, partialMatches: true);
        }
        else
        {
            status = inflater.DecompressZlib(data, actual, out consumed, out written);
        }

#if NET11_0_OR_GREATER
        OperationStatus expectedStatus;
        int expectedConsumed;
        int expectedWritten;
        if (raw)
        {
            using var decoder = new DeflateDecoder();
            expectedStatus = decoder.Decompress(data, expected, out expectedConsumed, out expectedWritten);
        }
        else
        {
            using var decoder = new ZLibDecoder();
            expectedStatus = decoder.Decompress(data, expected, out expectedConsumed, out expectedWritten);
        }

        if (expectedStatus == OperationStatus.Done)
        {
            FuzzAssert.True(status == InflateStatus.Done, "zlib-ng decompresses a datastream that the managed decoder rejects");
            FuzzAssert.True(consumed == expectedConsumed, "The datastream does not end where zlib-ng ends it");
            FuzzAssert.True(written == expectedWritten && actual.AsSpan(0, written).SequenceEqual(expected.AsSpan(0, expectedWritten)), "The decompressed bytes differ from those of zlib-ng");
        }
        else if (expectedStatus == OperationStatus.DestinationTooSmall)
        {
            FuzzAssert.True(status is InflateStatus.DestinationTooSmall or InflateStatus.InvalidData, "The output limit is not reported");
            if (status == InflateStatus.DestinationTooSmall)
            {
                FuzzAssert.True(actual.AsSpan().SequenceEqual(expected), "The decompressed bytes differ from those of zlib-ng");
            }
        }
        else
        {
            FuzzAssert.True(status != InflateStatus.Done, "The managed decoder decompresses a datastream that zlib-ng rejects");
        }
#else
        var reference = InflateWithStream(data, raw, expected, out var referenceWritten);
        if (status == InflateStatus.Done)
        {
            FuzzAssert.True(reference && referenceWritten == written && actual.AsSpan(0, written).SequenceEqual(expected.AsSpan(0, written)), "The decompressed bytes differ from those of zlib-ng");
        }
        else if (!reference)
        {
            FuzzAssert.True(status != InflateStatus.Done, "The managed decoder decompresses a datastream that zlib-ng rejects");
        }
#endif

        // The streaming decoder agrees with the whole-buffer decoder, whatever the pieces
        if (raw && written < InflateOutputLimit)
        {
            var inflated = InflateInPieces(data, pieceSize, out var streamingStatus);
            FuzzAssert.True((streamingStatus == InflateStatus.Done) == (status == InflateStatus.Done), "The streaming decoder and the whole-buffer decoder disagree");
            FuzzAssert.True(status != InflateStatus.Done || inflated.AsSpan().SequenceEqual(actual.AsSpan(0, written)), "The streaming decoder and the whole-buffer decoder give other bytes");
        }
    }

    /// <summary>
    /// The input is a byte of zlib level and strategy, a byte of piece size, 2 bytes of data length (up to 64 KiB), 2 bytes of
    /// position and one of value (a byte of the datastream to change) and the data, repeated in a pseudorandom order up to the
    /// length: long blocks, which the decoder reads with its table of pairs of literals when their codes are short.
    /// </summary>
    [FuzzTarget("imaging-inflate-long-blocks")]
    [FuzzSeedSource(nameof(GetInflateLongBlockSeeds))]
    [FuzzDictionary(nameof(InflateTokens))]
    internal static void InflateLongBlocksTarget(byte mode, byte pieceSizeByte, ushort length, ushort changePosition, byte change, ReadOnlySpan<byte> alphabet)
    {
        if (alphabet.IsEmpty)
            return;

        var data = new byte[length];
        var state = 0x9E3779B9u + mode;
        for (var i = 0; i < data.Length; i++)
        {
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            data[i] = alphabet[(int)(state % (uint)alphabet.Length)];
        }

        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, new ZLibCompressionOptions { CompressionLevel = mode % 10, CompressionStrategy = (ZLibCompressionStrategy)(mode / 10 % 5) }, leaveOpen: true))
        {
            zlib.Write(data);
        }

        var input = compressed.ToArray();
        if (input.Length == 0)
            return;

        // The output is followed by guard bytes: the decoder never writes after it
        var inflater = new DeflateInflater();
        var guarded = new byte[data.Length + InflateGuardLength];
        guarded.AsSpan(data.Length).Fill(InflateGuardByte);
        var output = guarded.AsSpan(0, data.Length);
        var status = inflater.DecompressZlib(input, output, out var consumed, out var written);
        FuzzAssert.True(status == InflateStatus.Done && consumed == input.Length && written == data.Length, "The zlib datastream of ZLibStream does not decompress");
        FuzzAssert.True(output.SequenceEqual(data), "The decompressed bytes differ from the data");
        FuzzAssert.True(guarded.AsSpan(data.Length).IndexOfAnyExcept(InflateGuardByte) < 0, "The decoder writes after the output");

        var inflated = InflateInPieces(input.AsSpan(2, input.Length - 6), (pieceSizeByte + 1) * 64, out status);
        FuzzAssert.True(status == InflateStatus.Done && inflated.AsSpan().SequenceEqual(data), "The deflate data pushed in pieces does not decompress to the data");

        // A changed byte: nothing is written after the output, and the base class library gives the same bytes when it decompresses
        if (change == 0)
            return;

        input[changePosition % input.Length] ^= change;
        status = inflater.DecompressZlib(input, output, out _, out written);
        FuzzAssert.True(guarded.AsSpan(data.Length).IndexOfAnyExcept(InflateGuardByte) < 0, "The decoder writes after the output for a changed datastream");
        if (status == InflateStatus.Done)
        {
            using var zlib = new ZLibStream(new MemoryStream(input), CompressionMode.Decompress);
            using var expected = new MemoryStream();
            zlib.CopyTo(expected);
            FuzzAssert.True(expected.ToArray().AsSpan().SequenceEqual(output[..written]), "The bytes of a changed datastream differ from those of ZLibStream");
        }
    }

#if !NET11_0_OR_GREATER
    private static bool InflateWithStream(ReadOnlySpan<byte> data, bool raw, byte[] output, out int written)
    {
        written = 0;
        try
        {
            using var input = new MemoryStream(data.ToArray());
            using Stream stream = raw ? new DeflateStream(input, CompressionMode.Decompress) : new ZLibStream(input, CompressionMode.Decompress);
            int read;
            while (written < output.Length && (read = stream.Read(output, written, output.Length - written)) > 0)
            {
                written += read;
            }

            return true;
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException)
        {
            return false;
        }
    }
#endif

    /// <summary>Decodes raw deflate data pushed in pieces into a window that slides, as the PNG decoder does.</summary>
    private static byte[] InflateInPieces(ReadOnlySpan<byte> data, int pieceSize, out InflateStatus status)
    {
        const int WindowSize = 32768;
        var inflater = new DeflateInflater();
        inflater.Reset();
        var window = new byte[WindowSize + 1024];
        var input = new byte[pieceSize + 1024];
        var inputLength = 0;
        var pushed = 0;
        var windowPosition = 0;
        var flushed = 0;
        using var result = new MemoryStream();
        while (true)
        {
            var inputPosition = 0;
            status = inflater.Decode(input.AsSpan(0, inputLength), ref inputPosition, window, ref windowPosition, partialMatches: false);
            result.Write(window, flushed, windowPosition - flushed);
            flushed = windowPosition;
            if (status is InflateStatus.Done or InflateStatus.InvalidData || result.Length > InflateOutputLimit)
                break;

            if (status == InflateStatus.DestinationTooSmall)
            {
                // Keep the last 32 KiB: the distances of the next matches
                window.AsSpan(windowPosition - WindowSize, WindowSize).CopyTo(window);
                windowPosition = WindowSize;
                flushed = WindowSize;
            }

            // The bytes not read yet come first, then the next piece
            input.AsSpan(inputPosition, inputLength - inputPosition).CopyTo(input);
            inputLength -= inputPosition;
            if (status == InflateStatus.NeedMoreData)
            {
                if (pushed == data.Length)
                    break;

                var count = Math.Min(pieceSize, data.Length - pushed);
                data.Slice(pushed, count).CopyTo(input.AsSpan(inputLength));
                inputLength += count;
                pushed += count;
            }
        }

        return result.ToArray();
    }

    private static IEnumerable<(string Name, byte[] Data)> GetInflateSeeds()
    {
        // The data of the unit tests at every level: empty, short, repetitive (distance 1 to 15 patterns, long runs),
        // text and noise (stored blocks)
        byte[] text = [.. "Meziantou.Framework.Imaging deflate data, Meziantou.Framework.Imaging deflate data"u8];
        var noise = new byte[2000];
        var patterns = new byte[4000];
        for (var i = 0; i < noise.Length; i++)
        {
            noise[i] = (byte)((i * 2654435761u) >> 24);
        }

        for (var i = 0; i < patterns.Length; i++)
        {
            patterns[i] = (byte)(i % (1 + (i / 256)));
        }

        for (var level = 0; level < 10; level++)
        {
            yield return (FormattableString.Invariant($"empty-{level}"), [(byte)level, 7]);
            yield return (FormattableString.Invariant($"text-{level}"), [(byte)level, 0, .. text]);
            yield return (FormattableString.Invariant($"noise-{level}"), [(byte)level, 200, .. noise]);
            yield return (FormattableString.Invariant($"patterns-{level}"), [(byte)level, 31, .. patterns]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetInflateLongBlockSeeds()
    {
        // Small differences around 0 (the filtered rows of a photo), text, one byte and every byte; level 6 with each strategy
        byte[] differences = [0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 255, 255, 255, 2, 254, 3, 253];
        byte[] text = [.. "Meziantou.Framework.Imaging deflate data"u8];
        byte[] all = [.. Enumerable.Range(0, 256).Select(static value => (byte)value)];
        foreach (var (name, alphabet) in new (string, byte[])[] { ("differences", differences), ("text", text), ("one", [7]), ("all", all) })
        {
            for (var strategy = 0; strategy < 5; strategy++)
            {
                yield return (FormattableString.Invariant($"{name}-{strategy}"), [(byte)((strategy * 10) + 6), 20, 0xFF, 0x7F, 0, 0x10, 0, .. alphabet]);
                yield return (FormattableString.Invariant($"{name}-{strategy}-changed"), [(byte)((strategy * 10) + 6), 3, 0x00, 0x60, 0x34, 0x12, 4, .. alphabet]);
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetInflateAgreementSeeds()
    {
        foreach (var seed in GetInflateSeeds())
        {
            var seedData = seed.Data.ToArray();
            var level = seedData[0];
            using var compressed = new MemoryStream();
            using (var zlib = new ZLibStream(compressed, new ZLibCompressionOptions { CompressionLevel = level }, leaveOpen: true))
            {
                zlib.Write(seedData, 2, seedData.Length - 2);
            }

            var input = compressed.ToArray();
            if (input.Length == 0)
                continue;

            yield return (seed.Name + "-zlib", [(byte)(seedData[1] << 1), .. input]);
            yield return (seed.Name + "-raw", [(byte)((seedData[1] << 1) | 1), .. input.AsSpan(2, input.Length - 6)]);
        }

        // The block types and the errors of the unit tests
        foreach (var (name, data) in InflateTestStreams)
        {
            yield return (name, [1, .. data]);
        }
    }

    /// <summary>Gets the raw deflate data of the unit tests: each block type, and the error cases of zlib.</summary>
    private static IEnumerable<(string Name, byte[] Data)> InflateTestStreams =>
    [
        ("stored", Convert.FromHexString("010300fcff616263")),
        ("stored-empty", Convert.FromHexString("010000ffff")),
        ("fixed-empty", Convert.FromHexString("0300")),
        ("fixed-distance-1", Convert.FromHexString("4b1c0549600800")),
        ("fixed-length-284-with-31-extra", Convert.FromHexString("ab18f90000")),
        ("dynamic-single-distance-code", Convert.FromHexString("05c0010900000080a0adf67f44ca")),
        ("dynamic-match", Convert.FromHexString("0dc0010900000080a0adf57f44890b")),
        ("dynamic-no-distance-code", Convert.FromHexString("0dc0010900000080a0adf57f4441")),
        ("stored-bad-length", Convert.FromHexString("010300fdff616263")),
        ("block-type-3", Convert.FromHexString("0700")),
        ("fixed-distance-too-far", Convert.FromHexString("4b044200")),
        ("fixed-literal-length-286", Convert.FromHexString("1b03")),
        ("fixed-distance-30", Convert.FromHexString("4b043e00")),
        ("dynamic-match-without-distance-code", Convert.FromHexString("0dc0010900000080a0adf57f44c120")),
        ("dynamic-missing-end-of-block", Convert.FromHexString("05c0010900000080a0adfaff84")),
        ("dynamic-over-subscribed", Convert.FromHexString("05c0010900000080a0adfa7f8402")),
        ("dynamic-incomplete", Convert.FromHexString("05c0010900000080a0adf57f4402")),
        ("dynamic-too-many-distance-codes", Convert.FromHexString("0dde01090000008020")),
        ("dynamic-repeat-first", Convert.FromHexString("0d8005090000008002")),
        ("dynamic-repeat-beyond", Convert.FromHexString("0dc0010900000080a0adf57f44fd07")),
        ("dynamic-precode-over-subscribed", Convert.FromHexString("0dc081040000004010")),
        ("dynamic-precode-incomplete", Convert.FromHexString("0dc001080000008020")),
    ];
}
