// Compiled into Meziantou.Framework.Compression and Meziantou.Framework.Imaging, internal to each, in the namespace of each library.
#if MEZIANTOU_FRAMEWORK_IMAGING
namespace Meziantou.Framework.Imaging.Internals.Deflate;
#else
namespace Meziantou.Framework.Compression.Internals.Deflate;
#endif

/// <summary>Computes the Huffman codes of the Deflate blocks.</summary>
internal static class DeflateHuffman
{
    /// <summary>The largest number of symbols of an alphabet: the literals and lengths.</summary>
    private const int MaxSymbolCount = 288;

    // The symbol is in the lowest bits of the keys to sort, under its frequency
    private const int SymbolBits = 9;

    /// <summary>
    /// Computes the lengths of the codes, at most <paramref name="maxLength"/> bits. A symbol that does not appear has no
    /// code (a length of 0), and a symbol that appears alone has a code of 1 bit.
    /// </summary>
    public static void ComputeLengths(ReadOnlySpan<int> frequencies, Span<byte> lengths, int maxLength)
    {
        lengths.Clear();
        Span<ulong> sorted = stackalloc ulong[MaxSymbolCount];
        var count = 0;
        for (var i = 0; i < frequencies.Length; i++)
        {
            if (frequencies[i] != 0)
            {
                sorted[count++] = ((ulong)(uint)frequencies[i] << SymbolBits) | (uint)i;
            }
        }

        if (count <= 2)
        {
            foreach (var item in sorted[..count])
            {
                lengths[(int)(item & ((1 << SymbolBits) - 1))] = 1;
            }

            return;
        }

        sorted = sorted[..count];
        sorted.Sort();

        // The leaves and the internal nodes are created by increasing weight: the two smallest nodes are at the head of one of the 2 queues
        Span<long> weights = stackalloc long[MaxSymbolCount];
        Span<int> leafParents = stackalloc int[MaxSymbolCount];
        Span<int> nodeParents = stackalloc int[MaxSymbolCount];
        var leaf = 0;
        var node = 0;
        for (var created = 0; created < count - 1; created++)
        {
            long weight = 0;
            for (var child = 0; child < 2; child++)
            {
                if (leaf < count && (node >= created || (long)(sorted[leaf] >> SymbolBits) <= weights[node]))
                {
                    weight += (long)(sorted[leaf] >> SymbolBits);
                    leafParents[leaf++] = created;
                }
                else
                {
                    weight += weights[node];
                    nodeParents[node++] = created;
                }
            }

            weights[created] = weight;
        }

        // From the root, the depth of each internal node, then of each leaf
        Span<int> depths = stackalloc int[MaxSymbolCount];
        Span<int> lengthCounts = stackalloc int[maxLength + 1];
        lengthCounts.Clear();
        depths[count - 2] = 0;
        for (var i = count - 3; i >= 0; i--)
        {
            depths[i] = depths[nodeParents[i]] + 1;
        }

        long used = 0;
        for (var i = 0; i < count; i++)
        {
            var length = Math.Min(depths[leafParents[i]] + 1, maxLength);
            lengthCounts[length]++;
            used += 1L << (maxLength - length);
        }

        // The codes that were shortened use more than the code space: lengthen the longest codes that can be until they fit
        var available = 1L << maxLength;
        while (used > available)
        {
            var length = maxLength - 1;
            while (lengthCounts[length] == 0)
            {
                length--;
            }

            lengthCounts[length]--;
            lengthCounts[length + 1]++;
            used -= 1L << (maxLength - length - 1);
        }

        // Use the space that is left, if any, to shorten the codes of the most frequent symbols first
        for (var length = 1; length < maxLength && used < available; length++)
        {
            while (lengthCounts[length + 1] > 0 && used + (1L << (maxLength - length - 1)) <= available)
            {
                lengthCounts[length + 1]--;
                lengthCounts[length]++;
                used += 1L << (maxLength - length - 1);
            }
        }

        // The least frequent symbols have the longest codes
        var index = 0;
        for (var length = maxLength; length > 0; length--)
        {
            for (var i = lengthCounts[length]; i > 0; i--)
            {
                lengths[(int)(sorted[index++] & ((1 << SymbolBits) - 1))] = (byte)length;
            }
        }
    }

    /// <summary>Computes the canonical codes from their lengths, with their bits reversed: Deflate writes the codes from their highest bit.</summary>
    public static void ComputeCodes(ReadOnlySpan<byte> lengths, Span<ushort> codes)
    {
        Span<int> lengthCounts = stackalloc int[DeflateConstants.MaxCodeLength + 1];
        lengthCounts.Clear();
        foreach (var length in lengths)
        {
            lengthCounts[length]++;
        }

        lengthCounts[0] = 0;
        Span<int> nextCodes = stackalloc int[DeflateConstants.MaxCodeLength + 2];
        nextCodes[0] = 0;
        for (var length = 0; length <= DeflateConstants.MaxCodeLength; length++)
        {
            nextCodes[length + 1] = (nextCodes[length] + lengthCounts[length]) << 1;
        }

        for (var i = 0; i < lengths.Length; i++)
        {
            var length = lengths[i];
            if (length != 0)
            {
                codes[i] = ReverseBits(nextCodes[length]++, length);
            }
        }
    }

    private static ushort ReverseBits(int value, int length)
    {
        var result = 0;
        for (var i = 0; i < length; i++)
        {
            result = (result << 1) | (value & 1);
            value >>= 1;
        }

        return (ushort)result;
    }
}
