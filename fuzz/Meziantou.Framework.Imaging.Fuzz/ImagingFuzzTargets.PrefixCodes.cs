using System.Buffers.Binary;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.Imaging.Fuzz;

/// <summary>
/// The length-limited prefix codes of the encoders (<see cref="CanonicalHuffmanBuilder"/>: WebP, JPEG XL, JPEG). The input
/// is a byte of maximum length (5 to 16), a byte of scale (the counts are shifted left by 0 to 16 bits), then the count of
/// each symbol (two bytes, big-endian), at most 2^maxLength symbols. The lengths are those of the reference construction
/// (the symbols sorted by a comparison of their counts, then their indexes); they are at most the maximum length, zero for
/// the unused symbols, one for a single used symbol, and complete (Kraft sum of one) for two used symbols or more.
/// </summary>
public static partial class ImagingFuzzTargets
{
    private static byte[][] PrefixCodeTokens => FuzzDictionary.Binary("\0\0", "\0\u0001", "\0\u0002", "\u0001\0", "ÿÿ", "\u0080\0");

    [FuzzTarget("imaging-prefix-code-lengths")]
    [FuzzSeedSource(nameof(GetPrefixCodeLengthsSeeds))]
    [FuzzDictionary(nameof(PrefixCodeTokens))]
    internal static void PrefixCodeLengthsTarget(byte maxLengthByte, byte shiftByte, ReadOnlySpan<byte> data)
    {
        var maxLength = 5 + (maxLengthByte % 12);
        var shift = shiftByte % 17;
        var histogram = new uint[Math.Min(data.Length / 2, Math.Min(1 << maxLength, 4096))];
        for (var i = 0; i < histogram.Length; i++)
        {
            histogram[i] = (uint)BinaryPrimitives.ReadUInt16BigEndian(data[(2 * i)..]) << shift;
        }

        var lengths = new byte[histogram.Length];
        lengths.AsSpan().Fill(0xAA);
        var scope = AllocationScope.Create(configuration: null);
        CanonicalHuffmanBuilder.BuildLengths(scope, histogram, maxLength, lengths);
        FuzzAssert.True(scope.LiveBytes == 0, $"The working memory ({scope.LiveBytes} bytes) is not released");
        var expected = ReferencePrefixCodeLengths(histogram, maxLength);
        FuzzAssert.True(lengths.AsSpan().SequenceEqual(expected), $"The lengths [{string.Join(", ", lengths)}] are not the reference lengths [{string.Join(", ", expected)}]");

        var used = 0;
        double kraft = 0;
        for (var i = 0; i < histogram.Length; i++)
        {
            FuzzAssert.True((histogram[i] == 0) == (lengths[i] == 0), $"Symbol {i} of count {histogram[i]} has length {lengths[i]}");
            FuzzAssert.True(lengths[i] <= maxLength, $"Symbol {i} has length {lengths[i]}, more than {maxLength}");
            if (lengths[i] != 0)
            {
                used++;
                kraft += Math.ScaleB(1, -lengths[i]);
            }
        }

        if (used == 1)
        {
            FuzzAssert.Equal(0.5, kraft, "A single used symbol does not have length 1");
        }
        else if (used > 1)
        {
            FuzzAssert.Equal(1.0, kraft, "The code is not complete");
        }
    }

    /// <summary>The lengths of the construction of <see cref="CanonicalHuffmanBuilder.BuildLengths"/>, with an array sort by a comparison.</summary>
    private static byte[] ReferencePrefixCodeLengths(uint[] histogram, int maxLength)
    {
        var lengths = new byte[histogram.Length];
        var symbols = Enumerable.Range(0, histogram.Length).Where(i => histogram[i] != 0).ToArray();
        if (symbols.Length == 1)
        {
            lengths[symbols[0]] = 1;
        }

        if (symbols.Length <= 1)
            return lengths;

        var counts = new long[symbols.Length];
        for (long minimum = 1; ; minimum *= 2)
        {
            for (var i = 0; i < symbols.Length; i++)
            {
                counts[i] = Math.Max(histogram[symbols[i]], minimum);
            }

            var order = Enumerable.Range(0, symbols.Length).ToArray();
            Array.Sort(order, (a, b) =>
            {
                var compare = counts[a].CompareTo(counts[b]);
                return compare != 0 ? compare : symbols[a].CompareTo(symbols[b]);
            });

            var leafCount = symbols.Length;
            var nodeCount = (2 * leafCount) - 1;
            var weights = new long[nodeCount];
            var parents = new int[nodeCount];
            for (var i = 0; i < leafCount; i++)
            {
                weights[i] = counts[order[i]];
            }

            int leafIndex = 0, internalIndex = leafCount;
            for (var next = leafCount; next < nodeCount; next++)
            {
                var first = Take(ref leafIndex, ref internalIndex, next);
                var second = Take(ref leafIndex, ref internalIndex, next);
                weights[next] = weights[first] + weights[second];
                parents[first] = next;
                parents[second] = next;
            }

            var depths = new int[nodeCount];
            for (var node = nodeCount - 2; node >= 0; node--)
            {
                depths[node] = depths[parents[node]] + 1;
            }

            if (depths.AsSpan(0, leafCount).ContainsAnyExceptInRange(0, maxLength))
                continue;

            for (var i = 0; i < leafCount; i++)
            {
                lengths[symbols[order[i]]] = (byte)depths[i];
            }

            return lengths;

            int Take(ref int leaf, ref int node, int next) => leaf < leafCount && (node >= next || weights[leaf] <= weights[node]) ? leaf++ : node++;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetPrefixCodeLengthsSeeds()
    {
        // The alphabets of the encoders: the code length code of WebP (19 symbols, 7 bits), a literal alphabet (256 symbols,
        // 15 bits), a green alphabet with a color cache (1,304 symbols, more than the stack holds) and JPEG (16 bits); counts
        // that make the Huffman tree deeper than the limit (Fibonacci), a single symbol, two symbols, none, and ties
        yield return ("code-length-code", PrefixCodeSeed(7, 0, [5, 0, 3, 9, 12, 40, 7, 1, 0, 0, 2, 0, 0, 0, 0, 0, 4, 6, 1]));
        yield return ("literals", PrefixCodeSeed(15, 0, [.. Enumerable.Range(0, 256).Select(i => (ushort)(1000 / (1 + Math.Min(i, 256 - i))))]));
        yield return ("green-with-cache", PrefixCodeSeed(15, 4, [.. Enumerable.Range(0, 1304).Select(i => (ushort)((i * 7919) % 97))]));
        yield return ("jpeg", PrefixCodeSeed(16, 16, [.. Enumerable.Range(0, 162).Select(i => (ushort)(i % 5 == 0 ? 0 : 65535 / (i + 1)))]));
        yield return ("fibonacci", PrefixCodeSeed(7, 0, [1, 1, 2, 3, 5, 8, 13, 21, 34, 55, 89, 144, 233, 377, 610, 987, 1597, 2584, 4181]));
        yield return ("fibonacci-scaled", PrefixCodeSeed(5, 16, [1, 1, 2, 3, 5, 8, 13, 21, 34, 55, 89, 144, 233, 377, 610, 987, 1597, 2584, 4181, 6765, 10946, 17711, 28657, 46368]));
        yield return ("single", PrefixCodeSeed(15, 0, [0, 0, 7, 0]));
        yield return ("two", PrefixCodeSeed(15, 0, [3, 0, 0, 1]));
        yield return ("none", PrefixCodeSeed(15, 0, [0, 0, 0]));
        yield return ("ties", PrefixCodeSeed(6, 0, [.. Enumerable.Repeat((ushort)4, 64)]));
    }

    private static byte[] PrefixCodeSeed(int maxLength, int shift, ushort[] counts)
    {
        var seed = new byte[2 + (2 * counts.Length)];
        seed[0] = (byte)(maxLength - 5);
        seed[1] = (byte)shift;
        for (var i = 0; i < counts.Length; i++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(seed.AsSpan(2 + (2 * i)), counts[i]);
        }

        return seed;
    }
}
