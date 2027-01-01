using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>The layout of the symbol histograms of a prefix code group, and the estimates of their coded size.</summary>
internal sealed partial class Vp8LEncoder
{
    /// <summary>The size of the green alphabet: 256 literals, 24 length prefixes and the color cache indexes.</summary>
    private static int GreenAlphabetSize(int cacheBits) => NumLiteralCodes + NumLengthCodes + (cacheBits == 0 ? 0 : 1 << cacheBits);

    /// <summary>
    /// The number of entries of the histograms of a group: green (<see cref="GreenAlphabetSize"/>), red, blue, alpha (256
    /// each) and distance (40), in this order.
    /// </summary>
    private static int HistogramSize(int cacheBits) => GreenAlphabetSize(cacheBits) + (3 * NumLiteralCodes) + NumDistanceCodes;

    /// <summary>The number of alphabets of a group.</summary>
    private const int AlphabetCount = 5;

    /// <summary>The number of symbols of a word of a usage mask (<see cref="MeasureAlphabet"/>).</summary>
    private const int MaskBits = 64;

    /// <summary>The start and the length of an alphabet (0 green, 1 red, 2 blue, 3 alpha, 4 distance) in the histograms of a group.</summary>
    private static (int Start, int Length) GetAlphabetRange(int alphabet, int greenSize) => alphabet switch
    {
        0 => (0, greenSize),
        AlphabetCount - 1 => (greenSize + (3 * NumLiteralCodes), NumDistanceCodes),
        _ => (greenSize + ((alphabet - 1) * NumLiteralCodes), NumLiteralCodes),
    };

    /// <summary>The estimated size, in bits, of the five prefix codes of a group and of the symbols it codes (extra bits excluded).</summary>
    private static double EstimateGroupBits(ReadOnlySpan<uint> histogram, int greenSize)
    {
        var bits = 0.0;
        for (var alphabet = 0; alphabet < AlphabetCount; alphabet++)
        {
            var (start, length) = GetAlphabetRange(alphabet, greenSize);
            bits += EstimateAlphabetBits(histogram.Slice(start, length));
        }

        return bits;
    }

    /// <summary>The estimated size of one prefix code and its symbols.</summary>
    /// <remarks>
    /// The symbols cost their Shannon information, but at least one bit each (a prefix code cannot do better), and nothing
    /// when a single symbol is used (a zero-bit code). The code itself costs about 40 bits, 3 per used symbol and 7 per run
    /// of unused symbols (the run-length coding of the code lengths); a simple code of one or two literals costs 11 or 19.
    /// </remarks>
    internal static double EstimateAlphabetBits(ReadOnlySpan<uint> counts)
    {
        Span<ulong> masks = stackalloc ulong[GetMaskLength(counts.Length)];
        var total = MeasureAlphabet(counts, masks);
        return EstimateMeasuredAlphabetBits(counts, default, masks, default, total, double.PositiveInfinity);
    }

    /// <summary>The number of words of the usage mask of an alphabet.</summary>
    internal static int GetMaskLength(int symbolCount) => (symbolCount + MaskBits - 1) / MaskBits;

    /// <summary>Computes the usage mask of an alphabet (a bit per symbol, set when it is used) and returns the sum of its counts.</summary>
    internal static long MeasureAlphabet(ReadOnlySpan<uint> counts, Span<ulong> masks)
    {
        long total = 0;
        for (var word = 0; word < masks.Length; word++)
        {
            var block = counts.Slice(word * MaskBits, Math.Min(MaskBits, counts.Length - (word * MaskBits)));
            var mask = 0ul;
            var i = 0;
            if (Vector128.IsHardwareAccelerated)
            {
                // The sums of a word do not overflow: an image has at most 2^28 pixels
                var sums = Vector128<uint>.Zero;
                for (; i <= block.Length - Vector128<uint>.Count; i += Vector128<uint>.Count)
                {
                    var values = Vector128.Create(block.Slice(i, Vector128<uint>.Count));
                    if (values != Vector128<uint>.Zero)
                    {
                        sums += values;
                        mask |= (ulong)(~Vector128.Equals(values, Vector128<uint>.Zero).ExtractMostSignificantBits() & 0xF) << i;
                    }
                }

                total += Vector128.Sum(sums);
            }

            for (; i < block.Length; i++)
            {
                total += block[i];
                mask |= block[i] != 0 ? 1ul << i : 0;
            }

            masks[word] = mask;
        }

        return total;
    }

    /// <summary>
    /// The estimated size of one prefix code and its symbols: the counts of <paramref name="counts"/>, plus those of
    /// <paramref name="other"/> when it is not empty. Each histogram comes with its usage mask, and <paramref name="total"/> is
    /// the sum of all the counts. An estimate of <paramref name="limit"/> or more is not exact: the result is then between both.
    /// </summary>
    internal static double EstimateMeasuredAlphabetBits(ReadOnlySpan<uint> counts, ReadOnlySpan<uint> other, ReadOnlySpan<ulong> masks, ReadOnlySpan<ulong> otherMasks, long total, double limit)
    {
        var merged = !other.IsEmpty;
        var used = 0;
        var gaps = 0;
        var last = -1;
        var carry = 1ul; // a run of unused symbols starts after a used one, or at the first symbol
        for (var word = 0; word < masks.Length; word++)
        {
            var mask = merged ? masks[word] | otherMasks[word] : masks[word];
            var symbols = Math.Min(MaskBits, counts.Length - (word * MaskBits));
            used += BitOperations.PopCount(mask);
            gaps += BitOperations.PopCount(~mask & ((mask << 1) | carry) & (ulong.MaxValue >> (MaskBits - symbols)));
            carry = mask >> (MaskBits - 1);
            if (mask != 0)
            {
                last = (word * MaskBits) + BitOperations.Log2(mask);
            }
        }

        if (used <= 1)
            return used == 0 || last < 2 ? 4 : 11;

        if (used == 2 && last < NumLiteralCodes)
            return 19 + total;

        // The symbols are added in the order of the alphabet, as the rounding of the sum depends on it. The sum only grows
        var log2Total = Log2Count(total);
        var bits = 40.0 + (3.0 * used) + (7.0 * gaps);
        for (var word = 0; word < masks.Length && bits < limit; word++)
        {
            var mask = merged ? masks[word] | otherMasks[word] : masks[word];
            for (; mask != 0; mask &= mask - 1)
            {
                var symbol = (word * MaskBits) + BitOperations.TrailingZeroCount(mask);
                var count = merged ? counts[symbol] + other[symbol] : counts[symbol];
                bits += Math.Max(count * (log2Total - Log2Count(count)), count);
            }
        }

        return bits;
    }

    /// <summary>
    /// The estimates of the groups being merged: for each alphabet of each group, its usage mask, the sum of its counts and its
    /// estimated size, so that a pair of groups only reads the symbols that one of them uses.
    /// </summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly ref struct GroupEstimates(Span<uint> histograms, int greenSize, Span<ulong> groupMasks, Span<double> alphabetBits, Span<long> alphabetTotals)
    {
        private readonly Span<uint> _histograms = histograms;
        private readonly Span<ulong> _masks = groupMasks;
        private readonly Span<double> _bits = alphabetBits;
        private readonly Span<long> _totals = alphabetTotals;

        private int Size => greenSize + (3 * NumLiteralCodes) + NumDistanceCodes;

        /// <summary>The number of words of the usage masks of a group.</summary>
        public static int GetGroupMaskLength(int greenSize) => GetMaskLength(greenSize) + (3 * GetMaskLength(NumLiteralCodes)) + GetMaskLength(NumDistanceCodes);

        /// <summary>Measures the histograms of a group.</summary>
        /// <returns>The estimated size of the group, as <see cref="EstimateGroupBits"/>.</returns>
        public double Measure(int group)
        {
            var bits = 0.0;
            for (var alphabet = 0; alphabet < AlphabetCount; alphabet++)
            {
                var counts = GetCounts(group, alphabet);
                var masks = GetMasks(group, alphabet);
                var index = (group * AlphabetCount) + alphabet;
                _totals[index] = MeasureAlphabet(counts, masks);
                _bits[index] = EstimateMeasuredAlphabetBits(counts, default, masks, default, _totals[index], double.PositiveInfinity);
                bits += _bits[index];
            }

            return bits;
        }

        /// <summary>Gets the estimated size of the group that would code the symbols of two groups, or any value from <paramref name="limit"/> when it is not less.</summary>
        public double EstimateMerged(int first, int second, double limit)
        {
            var bits = 0.0;
            for (var alphabet = 0; alphabet < AlphabetCount && bits < limit; alphabet++)
            {
                var firstIndex = (first * AlphabetCount) + alphabet;
                var secondIndex = (second * AlphabetCount) + alphabet;
                if (_totals[firstIndex] == 0)
                {
                    bits += _bits[secondIndex];
                }
                else if (_totals[secondIndex] == 0)
                {
                    bits += _bits[firstIndex];
                }
                else
                {
                    bits += EstimateMeasuredAlphabetBits(GetCounts(first, alphabet), GetCounts(second, alphabet), GetMasks(first, alphabet), GetMasks(second, alphabet), _totals[firstIndex] + _totals[secondIndex], limit - bits);
                }
            }

            return bits;
        }

        private ReadOnlySpan<uint> GetCounts(int group, int alphabet)
        {
            var (start, length) = GetAlphabetRange(alphabet, greenSize);
            return _histograms.Slice((group * Size) + start, length);
        }

        private Span<ulong> GetMasks(int group, int alphabet)
        {
            var greenLength = GetMaskLength(greenSize);
            var literalLength = GetMaskLength(NumLiteralCodes);
            var start = group * GetGroupMaskLength(greenSize);
            return alphabet switch
            {
                0 => _masks.Slice(start, greenLength),
                AlphabetCount - 1 => _masks.Slice(start + greenLength + (3 * literalLength), GetMaskLength(NumDistanceCodes)),
                _ => _masks.Slice(start + greenLength + ((alphabet - 1) * literalLength), literalLength),
            };
        }
    }

    private static double Log2Count(long value) => value < Log2Table.Length ? Log2Table[value] : Math.Log2(value);

    /// <summary>Computes the cost of each symbol of the five alphabets of a group (<see cref="ComputeSymbolCosts"/>).</summary>
    private static void ComputeGroupCosts(ReadOnlySpan<uint> histogram, Span<float> costs, int greenSize)
    {
        ComputeSymbolCosts(histogram[..greenSize], costs[..greenSize]);
        for (var alphabet = 0; alphabet < 4; alphabet++)
        {
            var start = greenSize + (alphabet * NumLiteralCodes);
            var length = alphabet == 3 ? NumDistanceCodes : NumLiteralCodes;
            ComputeSymbolCosts(histogram.Slice(start, length), costs.Slice(start, length));
        }
    }

    /// <summary>
    /// The cost, in bits, of each symbol of an alphabet coded with a prefix code built from <paramref name="counts"/>: its
    /// Shannon information (at least one bit), nothing for the only used symbol, and more than the rarest used symbol for an
    /// unused one.
    /// </summary>
    private static void ComputeSymbolCosts(ReadOnlySpan<uint> counts, Span<float> costs)
    {
        long total = 0;
        var used = 0;
        foreach (var count in counts)
        {
            total += count;
            if (count != 0)
            {
                used++;
            }
        }

        if (total == 0)
        {
            costs.Fill(8);
            return;
        }

        var log2Total = Log2Count(total);
        var unused = (float)(log2Total + 2);
        for (var i = 0; i < counts.Length; i++)
        {
            var count = counts[i];
            costs[i] = count == 0 ? unused : used == 1 ? 0 : (float)Math.Max(1, log2Total - Log2Count(count));
        }
    }
}
