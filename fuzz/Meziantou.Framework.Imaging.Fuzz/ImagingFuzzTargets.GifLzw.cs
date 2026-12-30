using System.Runtime.InteropServices;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.Imaging.Fuzz;

/// <summary>
/// The LZW decoder of GIF images (<see cref="GifLzwDecoder"/>). The input is a byte of minimum code size (1 to 11), a byte
/// of row length, a byte of piece length, then the codes. The indices, the end and the errors are the ones of a decoder that
/// follows Appendix F of the specification literally, whether the indices are read at once, by rows from all the codes, or
/// by rows from pieces of the codes; and nothing is written after the output.
/// </summary>
public static partial class ImagingFuzzTargets
{
    private const int GifLzwOutputLimit = 1 << 18;
    private const int GifLzwGuardLength = 64;
    private const byte GifLzwGuardByte = 0xCD;

    private static byte[][] GifLzwTokens =>
    FuzzDictionary.Binary([
        // The minimum code size 8: a clear code, a literal and the next table code (KwKwK)
        "\0\u0001", "\0\u0003\u0008", "\u0001\u0001", "\0", "ÿÿ", "\u0084", "\u008C",
    ]);

    [FuzzTarget("imaging-gif-lzw", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetGifLzwSeeds))]
    [FuzzDictionary(nameof(GifLzwTokens))]
    internal static void GifLzwTarget(byte minimumCodeSizeByte, byte rowLengthByte, byte pieceLengthByte, ReadOnlySpan<byte> data)
    {
        var minimumCodeSize = 1 + (minimumCodeSizeByte % 11);
        var expected = DecodeGifLzwReference(data, minimumCodeSize, out var expectedError, out var expectedEnd);
        using var decoder = new GifLzwDecoder(AllocationScope.Create(configuration: null));

        // The large pieces and rows go through the fast loop, the small ones through the codes decoded one by one
        CheckGifLzw(decoder, data, minimumCodeSize, expected, expectedError, expectedEnd, GifLzwOutputLimit, data.Length);
        CheckGifLzw(decoder, data, minimumCodeSize, expected, expectedError, expectedEnd, 1 + (rowLengthByte * 4), data.Length);
        CheckGifLzw(decoder, data, minimumCodeSize, expected, expectedError, expectedEnd, 1 + (rowLengthByte * 4), 1 + pieceLengthByte);
    }

    private static void CheckGifLzw(GifLzwDecoder decoder, ReadOnlySpan<byte> data, int minimumCodeSize, List<byte> expected, bool expectedError, bool expectedEnd, int rowLength, int pieceLength)
    {
        var guarded = new byte[GifLzwOutputLimit + GifLzwGuardLength];
        guarded.AsSpan().Fill(GifLzwGuardByte);
        decoder.Reset(minimumCodeSize);
        var written = 0;
        var failed = false;
        try
        {
            while (!data.IsEmpty && written < GifLzwOutputLimit)
            {
                var length = Math.Min(pieceLength, data.Length);
                var piece = data[..length];
                data = data[length..];
                while (written < GifLzwOutputLimit)
                {
                    // A row, or what is left of it after the previous piece
                    var row = Math.Min(rowLength - (written % rowLength), GifLzwOutputLimit - written);
                    var count = decoder.Decode(ref piece, guarded.AsSpan(written, row));
                    written += count;
                    if (count < row)
                        break;
                }

                FuzzAssert.True(written == GifLzwOutputLimit || piece.IsEmpty, "The decoder stops before the end of its input");
            }
        }
        catch (InvalidImageContentException)
        {
            failed = true;
        }

        FuzzAssert.Equal(expectedError, failed, "The decoder and the reference do not reject the same codes");
        if (!failed)
        {
            FuzzAssert.Equal(expected.Count, written, "The number of indices");
            FuzzAssert.True(written == GifLzwOutputLimit || decoder.IsEnded == expectedEnd, "The decoder and the reference do not end alike");
        }

        FuzzAssert.True(guarded.AsSpan(0, expected.Count).SequenceEqual(CollectionsMarshal.AsSpan(expected)), "The indices differ from the reference");
        FuzzAssert.True(guarded.AsSpan(GifLzwOutputLimit).IndexOfAnyExcept(GifLzwGuardByte) < 0, "The decoder writes after the output");
    }

    /// <summary>Decodes the codes with a table of whole strings, up to <see cref="GifLzwOutputLimit"/> indices.</summary>
    private static List<byte> DecodeGifLzwReference(ReadOnlySpan<byte> data, int minimumCodeSize, out bool error, out bool end)
    {
        error = false;
        end = false;
        var output = new List<byte>();
        var clearCode = 1 << minimumCodeSize;
        var table = new List<byte[]>();
        byte[]? previous = null;
        var codeSize = minimumCodeSize + 1;
        var position = 0;
        while (output.Count < GifLzwOutputLimit && position + codeSize <= data.Length * 8)
        {
            var code = 0;
            for (var i = 0; i < codeSize; i++, position++)
            {
                code |= ((data[position >> 3] >> (position & 7)) & 1) << i;
            }

            if (code == clearCode)
            {
                table.Clear();
                previous = null;
                codeSize = minimumCodeSize + 1;
                continue;
            }

            if (code == clearCode + 1)
            {
                end = true;
                break;
            }

            var index = code - clearCode - 2;
            byte[]? current = code < clearCode
                ? code <= byte.MaxValue ? [(byte)code] : null
                : index < table.Count ? table[index]
                : index == table.Count && previous is not null && clearCode + 2 + index < GifLzwDecoder.MaxCodes ? [.. previous, previous[0]]
                : null;
            if (current is null)
            {
                error = true;
                break;
            }

            if (previous is not null && clearCode + 2 + table.Count < GifLzwDecoder.MaxCodes)
            {
                table.Add([.. previous, current[0]]);
            }

            if (clearCode + 2 + table.Count >= 1 << codeSize && codeSize < 12)
            {
                codeSize++;
            }

            output.AddRange(current.AsSpan(0, Math.Min(current.Length, GifLzwOutputLimit - output.Count)));
            previous = current;
        }

        return output;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetGifLzwSeeds()
    {
        // The streams of the unit tests: runs longer than a row, periodic and random indices, every code size, a table that
        // stays full, a clear in the middle, and malformed codes
        yield return ("run", [7, 20, 254, .. PackGifLzw(8, EncodeGifLzw(8, 6000, _ => 3))]);
        yield return ("run-small-codes", [1, 5, 9, .. PackGifLzw(2, EncodeGifLzw(2, 3000, _ => 1))]);
        yield return ("period-of-37", [7, 95, 254, .. PackGifLzw(8, EncodeGifLzw(8, 8000, i => (byte)(i % 37)))]);
        yield return ("gradient", [7, 95, 254, .. PackGifLzw(8, EncodeGifLzw(8, 6000, i => (byte)((i / 5) + (i % 3))))]);
        yield return ("noise-full-table", [1, 95, 200, .. PackGifLzw(2, EncodeGifLzw(2, 20000, i => (byte)((i * 2654435761L >> 13) & 3)))]);
        yield return ("one-bit", [0, 3, 0, .. PackGifLzw(1, EncodeGifLzw(1, 500, i => (byte)((i * 2654435761L >> 13) & 1)))]);
        yield return ("clear-in-the-middle", [1, 1, 4, .. PackGifLzw(2, [4, 1, 6, 6, 2, 4, 3, 6, 5])]);
        yield return ("no-initial-clear", [1, 1, 4, .. PackGifLzw(2, [1, 6, 7, 5])]);
        yield return ("code-above-the-next", [1, 1, 4, .. PackGifLzw(2, [4, 0, 7, 5])]);
        yield return ("table-code-after-a-clear", [1, 1, 4, .. PackGifLzw(2, [4, 6, 5])]);
        yield return ("literal-above-a-byte", [8, 1, 4, .. PackGifLzw(9, [512, 1, 300, 513])]);
        yield return ("literals-of-10-bits", [8, 1, 4, .. PackGifLzw(9, [512, 1, 44, 514, 515, 2, 513])]);
    }

    /// <summary>Gets the codes of a stream that starts with a clear code and never clears the table again.</summary>
    private static List<int> EncodeGifLzw(int minimumCodeSize, int count, Func<int, byte> getIndex)
    {
        var clearCode = 1 << minimumCodeSize;
        var codes = new List<int> { clearCode };
        var table = new Dictionary<(int Prefix, byte Index), int>();
        int prefix = getIndex(0);
        for (var i = 1; i < count; i++)
        {
            var index = getIndex(i);
            if (table.TryGetValue((prefix, index), out var code))
            {
                prefix = code;
                continue;
            }

            codes.Add(prefix);
            if (clearCode + 2 + table.Count < GifLzwDecoder.MaxCodes)
            {
                table[(prefix, index)] = clearCode + 2 + table.Count;
            }

            prefix = index;
        }

        codes.Add(prefix);
        codes.Add(clearCode + 1);
        return codes;
    }

    /// <summary>Packs codes with the code sizes of a decoder: the size grows with the table, one entry per code after the first.</summary>
    private static byte[] PackGifLzw(int minimumCodeSize, List<int> codes)
    {
        var clearCode = 1 << minimumCodeSize;
        var codeSize = minimumCodeSize + 1;
        var next = clearCode + 2;
        var hasPrevious = false;
        var bits = new List<bool>();
        foreach (var code in codes)
        {
            for (var i = 0; i < codeSize; i++)
            {
                bits.Add(((code >> i) & 1) != 0);
            }

            if (code == clearCode)
            {
                codeSize = minimumCodeSize + 1;
                next = clearCode + 2;
                hasPrevious = false;
                continue;
            }

            if (hasPrevious && next < GifLzwDecoder.MaxCodes)
            {
                next++;
            }

            hasPrevious = true;
            if (next >= 1 << codeSize && codeSize < 12)
            {
                codeSize++;
            }
        }

        var data = new byte[(bits.Count + 7) / 8];
        for (var i = 0; i < bits.Count; i++)
        {
            data[i >> 3] |= (byte)((bits[i] ? 1 : 0) << (i & 7));
        }

        return data;
    }
}
