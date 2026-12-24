using System.IO.Compression;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Pdf.Filters;

namespace Meziantou.Framework.Pdf.Fuzz;

public static partial class PdfFuzzTargets
{
    private static readonly byte[][] DamagedFlateTokens = FuzzDictionary.Binary("\0", "\0\0\0\0", "\u0001", "ÿ", "ÿÿÿÿ", "abcabcabc");

    /// <summary>
    /// The input is the number of times the data is repeated, then the data: compressed, and followed by a block that is not
    /// valid, it is decoded entirely, whatever the size of the reads of the decoder.
    /// </summary>
    [FuzzTarget("pdf-flate-damage", MaxLength = 8 * 1024)]
    [FuzzSeedSource(nameof(GetDamagedFlateSeeds))]
    [FuzzDictionary(nameof(DamagedFlateTokens))]
    internal static void DamagedFlate(byte repeatByte, ReadOnlySpan<byte> data)
    {
        var expected = new byte[data.Length * (1 + (repeatByte % 32))];
        for (var i = 0; i < expected.Length; i++)
        {
            expected[i] = data[i % data.Length];
        }

        using var stream = new MemoryStream();
        using var zlib = new ZLibStream(stream, repeatByte < 128 ? CompressionLevel.Optimal : CompressionLevel.NoCompression);
        zlib.Write(expected);
        zlib.Flush();

        // The type 3 of a block does not exist (RFC 1951, 3.2.3)
        stream.Write([0x07, 0, 0, 0]);
        var encoded = stream.ToArray();
        byte[] decoded;
        bool isDamaged;
        try
        {
            decoded = FlateFilter.Decode(encoded, expected.Length, out isDamaged);
        }
        catch (InvalidPdfContentException)
        {
            FuzzAssert.Equal(0, expected.Length, "The data before the damage is lost");
            return;
        }

        FuzzAssert.True(isDamaged, "The damage is not reported");
        FuzzAssert.True(decoded.AsSpan().SequenceEqual(expected), $"{decoded.Length} bytes are decoded instead of the {expected.Length} bytes before the damage");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetDamagedFlateSeeds()
    {
        yield return ("empty", [0]);
        yield return ("byte", [0, 0]);
        yield return ("short", [0, 1, 2, 3, 0]);
        yield return ("stored", [129, .. Enumerable.Range(0, 5000).Select(i => (byte)(i * 7))]);
        yield return ("repeated", [31, .. Enumerable.Range(0, 5000).Select(i => (byte)(i * i))]);
        yield return ("zeros", [31, .. new byte[4000]]);
    }
}
