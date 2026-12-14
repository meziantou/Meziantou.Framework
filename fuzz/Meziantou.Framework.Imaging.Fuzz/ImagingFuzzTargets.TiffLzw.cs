using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.Imaging.Fuzz;

/// <summary>
/// The LZW decoder of TIFF strips and tiles (<see cref="TiffLzwDecoder"/>). The input is the size of the block (two bytes,
/// big-endian), then the LZW data. The block decodes to the same result and the same bytes into a buffer filled with zeros
/// and into one filled with 0xFF; a smaller buffer receives the first bytes of that output, without error; and the encoder
/// of the library compresses the output to data that decodes back to it.
/// </summary>
public static partial class ImagingFuzzTargets
{
    private static byte[][] TiffLzwTokens =>
    FuzzDictionary.Binary([
        // The clear code and the end of information code at the start of a byte, in 9 bits, then common byte codes
        "\u0080\0", "\u0080\u0080", "\u0080@", "\0\0", "\0\u0080", "ÿÿ", "\u0001\u0000", "\u007FÀ",
    ]);

    [FuzzTarget("imaging-tiff-lzw", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetTiffLzwSeeds))]
    [FuzzDictionary(nameof(TiffLzwTokens))]
    internal static void TiffLzwTarget(byte capacityByte1, byte capacityByte2, ReadOnlySpan<byte> data)
    {
        var capacity = (capacityByte1 << 8) | capacityByte2;
        var block = data.ToArray();
        var scope = AllocationScope.Create(configuration: null);
        using var decoder = new TiffLzwDecoder(scope);
        var zeros = new byte[capacity];
        var result = decoder.TryDecode(block, zeros, out var written);
        FuzzAssert.True(written >= 0 && written <= capacity, $"The decoder reports {written} bytes for a block of {capacity}");

        var ones = new byte[capacity];
        ones.AsSpan().Fill(0xFF);
        FuzzAssert.Equal(result, decoder.TryDecode(block, ones, out var writtenOnes), "The result depends on the content of the block buffer");
        FuzzAssert.Equal(written, writtenOnes, "The number of bytes depends on the content of the block buffer");
        var output = zeros.AsSpan(0, written);
        FuzzAssert.True(output.SequenceEqual(ones.AsSpan(0, written)), "The bytes depend on the content of the block buffer");

        if (written > 0)
        {
            // The codes before the output is full are the same: a code the block reads after them cannot be an error
            var shorter = new byte[written / 2];
            shorter.AsSpan().Fill(0xAA);
            FuzzAssert.True(decoder.TryDecode(block, shorter, out var shorterWritten), "The block fails in a smaller buffer");
            FuzzAssert.Equal(shorter.Length, shorterWritten, "A smaller buffer is not filled");
            FuzzAssert.True(shorter.AsSpan().SequenceEqual(output[..shorter.Length]), "A smaller buffer receives other bytes");
        }

        using var buffer = new ImageOutputBuffer(scope);
        using (var encoder = new TiffLzwEncoder(scope))
        {
            encoder.Encode(output, buffer);
        }

        var decoded = new byte[written];
        FuzzAssert.True(decoder.TryDecode(buffer.WrittenMemory.Span, decoded, out var decodedWritten), "The encoded output is malformed");
        FuzzAssert.Equal(written, decodedWritten, "The encoded output decodes to another number of bytes");
        FuzzAssert.True(decoded.AsSpan().SequenceEqual(output), "The encoded output decodes to other bytes");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetTiffLzwSeeds()
    {
        // The strips of the unit tests: the example of TIFF 6.0 (section 13), table codes that are the entry being defined
        // or an earlier one, a clear in the middle, and malformed codes (a code the table does not hold, a table code
        // after a clear, data that stops before the block is full)
        yield return ("specification-example", Pack(9, 256, 7, 258, 8, 8, 258, 6, 6, 257));
        yield return ("entry-being-defined", Pack(3, 256, 7, 258, 257));
        yield return ("earlier-entry", Pack(7, 256, 7, 8, 258, 260, 257));
        yield return ("clear", Pack(9, 256, 7, 8, 258, 260, 256, 9, 258, 257));
        yield return ("unknown-code", Pack(4, 256, 7, 300));
        yield return ("table-code-after-clear", Pack(4, 256, 258));
        yield return ("truncated", Pack(4, 256, 7));

        // Strips of the encoder: the output of the horizontal predictor (short strings) and noise (the codes grow to 12
        // bits and the table is cleared)
        var predictor = new byte[3000];
        var noise = new byte[9000];
        var state = 12345u;
        for (var i = 0; i < noise.Length; i++)
        {
            state = (state * 1664525) + 1013904223;
            noise[i] = (byte)(state >> 24);
            if (i < predictor.Length)
            {
                predictor[i] = (state >> 28) switch
                {
                    < 8 => 0,
                    < 11 => 1,
                    < 14 => 255,
                    _ => (byte)(state >> 20),
                };
            }
        }

        yield return ("predictor", Encode(predictor));
        yield return ("noise", Encode(noise));

        static byte[] Pack(int capacity, params int[] codes)
        {
            // The codes of these strips are 9 bits long
            var result = new byte[2 + (((codes.Length * 9) + 7) / 8)];
            result[0] = (byte)(capacity >> 8);
            result[1] = (byte)capacity;
            var bit = 16;
            foreach (var code in codes)
            {
                for (var i = 8; i >= 0; i--, bit++)
                {
                    if (((code >> i) & 1) != 0)
                    {
                        result[bit >> 3] |= (byte)(0x80 >> (bit & 7));
                    }
                }
            }

            return result;
        }

        static byte[] Encode(byte[] samples)
        {
            var scope = AllocationScope.Create(configuration: null);
            using var buffer = new ImageOutputBuffer(scope);
            using (var encoder = new TiffLzwEncoder(scope))
            {
                encoder.Encode(samples, buffer);
            }

            return [(byte)(samples.Length >> 8), (byte)samples.Length, .. buffer.WrittenMemory.Span];
        }
    }
}
