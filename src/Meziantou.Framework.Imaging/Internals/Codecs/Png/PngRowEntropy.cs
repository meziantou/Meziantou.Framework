using System.Numerics;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Compares the entropy of filtered scanlines of the same length: the size of their bytes with a Huffman code of their own.
/// The computation only uses integers, so that every platform chooses the same filters.
/// </summary>
internal static class PngRowEntropy
{
    private const int TableBits = 12;
    private const int FractionBits = 12;

    /// <summary>The binary logarithms of the integers below 4096, in units of 1/4096.</summary>
    private static readonly int[] Logarithms = CreateLogarithms();

    /// <summary>
    /// Gets a value that grows when the entropy of the bytes decreases: the sum of <c>n * log2(n)</c> over the number of
    /// occurrences <c>n</c> of each byte. The entropy of <c>N</c> bytes is <c>N * log2(N)</c> minus this sum.
    /// </summary>
    /// <param name="data">The filtered bytes of a scanline.</param>
    /// <returns>The sum, in units of 1/4096 bit.</returns>
    public static long GetRedundancy(ReadOnlySpan<byte> data)
    {
        // Four counters per value: equal bytes follow each other in flat areas, and an increment would wait for the one before it
        Span<int> counts = stackalloc int[4 * 256];
        counts.Clear();
        var counts0 = counts[..256];
        var counts1 = counts.Slice(256, 256);
        var counts2 = counts.Slice(512, 256);
        var counts3 = counts.Slice(768, 256);
        while (data.Length >= 4)
        {
            counts0[data[0]]++;
            counts1[data[1]]++;
            counts2[data[2]]++;
            counts3[data[3]]++;
            data = data[4..];
        }

        foreach (var value in data)
        {
            counts0[value]++;
        }

        for (var i = 0; i < 256; i++)
        {
            counts0[i] += counts1[i] + counts2[i] + counts3[i];
        }

        return GetRedundancy(counts0);
    }

    /// <summary>Gets the sum of <c>n * log2(n)</c> over numbers of occurrences.</summary>
    /// <param name="counts">The numbers of occurrences.</param>
    /// <returns>The sum, in units of 1/4096 bit.</returns>
    public static long GetRedundancy(ReadOnlySpan<int> counts)
    {
        long sum = 0;
        foreach (var count in counts)
        {
            sum += count * (long)Log2(count);
        }

        return sum;
    }

    /// <summary>Gets the entropy of bytes from the number of occurrences of each value.</summary>
    /// <param name="counts">The numbers of occurrences.</param>
    /// <param name="length">The sum of <paramref name="counts"/>.</param>
    /// <returns>The number of bits of all the bytes, rounded down.</returns>
    public static long GetBits(ReadOnlySpan<int> counts, int length) => ((length * (long)Log2(length)) - GetRedundancy(counts)) >> FractionBits;

    /// <summary>Gets the binary logarithm of an integer, in units of 1/4096; 0 for 0.</summary>
    internal static int Log2(int value)
    {
        var logarithms = Logarithms;
        if ((uint)value < (uint)logarithms.Length)
            return logarithms[value];

        var shift = BitOperations.Log2((uint)value) + 1 - TableBits;
        return logarithms[value >> shift] + (shift << FractionBits);
    }

    private static int[] CreateLogarithms()
    {
        // One bit of the fraction per squaring of the mantissa, a number from 1 to 2 with 30 fraction bits
        var result = new int[1 << TableBits];
        for (var i = 1; i < result.Length; i++)
        {
            var exponent = BitOperations.Log2((uint)i);
            var mantissa = (ulong)i << (30 - exponent);
            var fraction = 0;
            for (var bit = 0; bit < FractionBits; bit++)
            {
                mantissa = (mantissa * mantissa) >> 30;
                fraction <<= 1;
                if (mantissa >= 1UL << 31)
                {
                    mantissa >>= 1;
                    fraction |= 1;
                }
            }

            result[i] = (exponent << FractionBits) | fraction;
        }

        return result;
    }
}
