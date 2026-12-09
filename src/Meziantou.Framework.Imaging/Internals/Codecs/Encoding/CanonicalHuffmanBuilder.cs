using System.Buffers;
using System.Diagnostics;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Builds the length-limited canonical prefix codes of the encoders (WebP, JPEG XL, progressive JPEG) from symbol histograms: Huffman code
/// lengths (two-queue construction over the symbols sorted by count, deterministic ties), limited to a maximum length by
/// raising the smallest counts until the tree fits, then the canonical codes in the decoder's bit order.
/// </summary>
internal static class CanonicalHuffmanBuilder
{
    // The alphabets whose working memory is on the stack (2.8 KB): larger ones rent it
    private const int StackSymbols = 64;

    // A sort key is the count of a leaf (at most 2^32) shifted above its index
    private const int KeyIndexBits = 31;
    private const ulong KeyIndexMask = (1UL << KeyIndexBits) - 1;

    /// <summary>Computes the code lengths of a histogram.</summary>
    /// <param name="histogram">The count of each symbol.</param>
    /// <param name="maxLength">The maximum code length (15 for symbols, 7 for the code-length code, 16 for JPEG).</param>
    /// <param name="lengths">Receives the length of each symbol: 0 for unused symbols; a single used symbol gets length 1 (a zero-bit code for the decoder).</param>
    public static void BuildLengths(ReadOnlySpan<uint> histogram, int maxLength, Span<byte> lengths)
    {
        lengths.Clear();
        var used = 0;
        var last = -1;
        for (var i = 0; i < histogram.Length; i++)
        {
            if (histogram[i] != 0)
            {
                used++;
                last = i;
            }
        }

        if (used == 0)
            return;

        if (used == 1)
        {
            lengths[last] = 1;
            return;
        }

        // The working memory: the used symbols, then the parent and depth of each node (5 ints per symbol), and the sort keys
        // then the weight of each node (3 words per symbol); on the stack for small alphabets
        int[]? rentedInts = null;
        ulong[]? rentedWords = null;
        Span<int> ints = used <= StackSymbols ? stackalloc int[StackSymbols * 5] : (rentedInts = ArrayPool<int>.Shared.Rent(used * 5));
        Span<ulong> words = used <= StackSymbols ? stackalloc ulong[StackSymbols * 3] : (rentedWords = ArrayPool<ulong>.Shared.Rent(used * 3));
        try
        {
            var nodeCount = (2 * used) - 1;
            var symbols = ints[..used];
            var parents = ints.Slice(used, nodeCount);
            var depths = ints.Slice(used + nodeCount, nodeCount);
            var keys = words[..used];
            var weights = words.Slice(used, nodeCount);
            var index = 0;
            for (var i = 0; i < histogram.Length; i++)
            {
                if (histogram[i] != 0)
                {
                    symbols[index++] = i;
                }
            }

            // Raise the smallest counts until the tree depth fits (the counts keep their relative order)
            for (long minimum = 1; ; minimum *= 2)
            {
                // The sort key of a leaf: its count, then its index (the order of the symbols). The count is at most 2^32 (a
                // larger minimum gives every leaf the same count, the shallowest tree), the index is below 2^31
                for (var i = 0; i < used; i++)
                {
                    var count = (ulong)Math.Max(histogram[symbols[i]], minimum);
                    Debug.Assert(count <= 1UL << 32);
                    keys[i] = (count << KeyIndexBits) | (uint)i;
                }

                if (TryBuild(symbols, keys, maxLength, lengths, weights, parents, depths))
                    return;
            }
        }
        finally
        {
            if (rentedInts is not null)
            {
                ArrayPool<int>.Shared.Return(rentedInts);
            }

            if (rentedWords is not null)
            {
                ArrayPool<ulong>.Shared.Return(rentedWords);
            }
        }
    }

    /// <summary>Assigns the canonical codes (shorter first, then increasing symbol), bit-reversed for least-significant-bit-first writing.</summary>
    public static void BuildCodes(ReadOnlySpan<byte> lengths, Span<ushort> codes)
    {
        Span<int> counts = stackalloc int[16];
        counts.Clear();
        foreach (var length in lengths)
        {
            counts[length]++;
        }

        counts[0] = 0;
        Span<int> next = stackalloc int[16];
        var code = 0;
        for (var length = 1; length < 16; length++)
        {
            code = (code + counts[length - 1]) << 1;
            next[length] = code;
        }

        for (var symbol = 0; symbol < lengths.Length; symbol++)
        {
            int length = lengths[symbol];
            codes[symbol] = length == 0 ? (ushort)0 : (ushort)Reverse(next[length]++, length);
        }
    }

    private static bool TryBuild(ReadOnlySpan<int> symbols, Span<ulong> keys, int maxLength, Span<byte> lengths, Span<ulong> weights, Span<int> parents, Span<int> depths)
    {
        var leafCount = symbols.Length;

        // Leaves sorted by count, then symbol (the keys are distinct: any sort gives this order); internal nodes are created
        // in nondecreasing weight order
        keys.Sort();
        var nodeCount = (2 * leafCount) - 1;
        for (var i = 0; i < leafCount; i++)
        {
            weights[i] = keys[i] >> KeyIndexBits;
        }

        var leafIndex = 0;
        var internalIndex = leafCount;
        var next = leafCount;
        while (next < nodeCount)
        {
            var first = Take(ref leafIndex, ref internalIndex, next, leafCount, weights);
            var second = Take(ref leafIndex, ref internalIndex, next, leafCount, weights);
            weights[next] = weights[first] + weights[second];
            parents[first] = next;
            parents[second] = next;
            next++;
        }

        // Depth of each leaf: walk to the root (the last node)
        depths[nodeCount - 1] = 0;
        for (var node = nodeCount - 2; node >= 0; node--)
        {
            depths[node] = depths[parents[node]] + 1;
        }

        for (var i = 0; i < leafCount; i++)
        {
            if (depths[i] > maxLength)
                return false;
        }

        for (var i = 0; i < leafCount; i++)
        {
            lengths[symbols[(int)(keys[i] & KeyIndexMask)]] = (byte)depths[i];
        }

        return true;
    }

    private static int Take(ref int leafIndex, ref int internalIndex, int next, int leafCount, ReadOnlySpan<ulong> weights)
    {
        // Prefer a leaf on ties (shallower trees)
        if (leafIndex < leafCount && (internalIndex >= next || weights[leafIndex] <= weights[internalIndex]))
            return leafIndex++;

        return internalIndex++;
    }

    private static int Reverse(int code, int length)
    {
        var result = 0;
        for (var i = 0; i < length; i++)
        {
            result = (result << 1) | (code & 1);
            code >>= 1;
        }

        return result;
    }
}
