using System.Buffers;

namespace Meziantou.Framework.Compression.Internals.BZip2;

/// <summary>
/// Sorts the suffixes of a text with the SA-IS algorithm (G. Nong, S. Zhang and W. H. Chan, "Two Efficient Algorithms for
/// Linear Time Suffix Array Construction", IEEE Transactions on Computers, 2011). The text ends with a sentinel, smaller
/// than every other symbol, that appears nowhere else.
/// </summary>
/// <remarks>
/// The types of the suffixes (S when a suffix is smaller than the next one, L otherwise) are unpredictable, so the loops
/// select the values instead of branching on the types.
/// </remarks>
internal static class SuffixArray
{
    /// <summary>The symbols of a text: the sentinel is 0, the other symbols are in <c>[1, alphabetSize)</c>.</summary>
    internal interface IText
    {
        int this[int index] { get; }
    }

    /// <summary>A text of symbols stored in an array of 16-bit integers.</summary>
    internal readonly struct UInt16Text(ushort[] array) : IText
    {
        public int this[int index] => array[index];
    }

    /// <summary>A text of integers stored in an array, as the reduced texts of the recursion.</summary>
    internal readonly struct IntText(int[] array, int offset) : IText
    {
        public int this[int index] => array[offset + index];
    }

    /// <summary>
    /// Sorts the suffixes of <paramref name="text"/>, of <paramref name="length"/> symbols (the sentinel included), into
    /// <paramref name="sa"/>, of at least <paramref name="length"/> items: the first one is the sentinel.
    /// </summary>
    public static void Sort<TText>(TText text, int[] sa, int length, int alphabetSize)
        where TText : struct, IText
    {
        // A level has at most half the symbols of the previous one, and writes one item after its LMS positions
        var types = ArrayPool<byte>.Shared.Rent(length);
        var lmsPositions = ArrayPool<int>.Shared.Rent(length + 1);
        SortCore(text, sa, length, alphabetSize, types, lmsPositions, 0);
        ArrayPool<int>.Shared.Return(lmsPositions);
        ArrayPool<byte>.Shared.Return(types);
    }

    private static void SortCore<TText>(TText text, int[] sa, int length, int alphabetSize, byte[] types, int[] lmsPositions, int lmsOffset)
        where TText : struct, IText
    {
        if (length is 1)
        {
            sa[0] = 0;
            return;
        }

        // The text of this level does not change: count its symbols once, and copy the bounds of the buckets from the counts
        var bounds = ArrayPool<int>.Shared.Rent(alphabetSize + 1);
        var buckets = ArrayPool<int>.Shared.Rent(alphabetSize);
        CountSymbols(text, length, bounds, alphabetSize);

        // The LMS positions (an S-suffix after an L-suffix), from the last one, which is the sentinel
        var lms = lmsPositions.AsSpan(lmsOffset);
        var lmsCount = FindLmsPositions(text, length, types, lms);

        // Stage 1: sort the LMS substrings
        GetBuckets(bounds, buckets, alphabetSize, end: true);
        sa.AsSpan(0, length).Fill(-1);
        foreach (var position in lms[..lmsCount])
        {
            sa[--buckets[text[position]]] = position;
        }

        InduceL(text, sa, length, bounds, buckets, alphabetSize);
        InduceS(text, sa, length, bounds, buckets, alphabetSize);

        // Compact the sorted LMS substrings into the first items
        var sortedCount = 0;
        for (var i = 0; i < length; i++)
        {
            var position = sa[i];
            var isLms = types[position] > types[Math.Max(position - 1, 0)];
            sa[sortedCount] = position;
            sortedCount += isLms ? 1 : 0;
        }

        // Name the LMS substrings. Two LMS positions are at least 2 symbols apart, so half the position is a unique index,
        // which gives the length of the substring of each position, and then its name.
        sa[lmsCount + (lms[0] / 2)] = 1;
        for (var i = 1; i < lmsCount; i++)
        {
            sa[lmsCount + (lms[i] / 2)] = lms[i - 1] - lms[i] + 1;
        }

        var name = -1;
        var previous = 0;
        var previousLength = 0;
        for (var i = 0; i < lmsCount; i++)
        {
            // The types do not need to be compared: those of a substring depend on its symbols and on its end, which is an S-suffix
            var position = sa[i];
            var substringLength = sa[lmsCount + (position / 2)];
            if (substringLength != previousLength || !AreEqual(text, position, previous, substringLength))
            {
                name++;
                previous = position;
                previousLength = substringLength;
            }

            sa[lmsCount + (position / 2)] = name;
        }

        // Stage 2: sort the reduced text (the names in the order of the text), stored in the last items. An item is never
        // written before it is read, as the index of the name of a position is not after its index in the reduced text.
        var reducedOffset = length - lmsCount;
        for (var i = 0; i < lmsCount; i++)
        {
            sa[length - 1 - i] = sa[lmsCount + (lms[i] / 2)];
        }

        if (name + 1 < lmsCount)
        {
            SortCore(new IntText(sa, reducedOffset), sa, lmsCount, name + 1, types, lmsPositions, lmsOffset + lmsCount);
        }
        else
        {
            for (var i = 0; i < lmsCount; i++)
            {
                sa[sa[reducedOffset + i]] = i;
            }
        }

        // Stage 3: induce the suffix array from the sorted LMS suffixes
        for (var i = 0; i < lmsCount; i++)
        {
            sa[i] = lms[lmsCount - 1 - sa[i]];
        }

        sa.AsSpan(lmsCount, length - lmsCount).Fill(-1);
        GetBuckets(bounds, buckets, alphabetSize, end: true);
        for (var i = lmsCount - 1; i >= 0; i--)
        {
            var j = sa[i];
            sa[i] = -1;
            sa[--buckets[text[j]]] = j;
        }

        InduceL(text, sa, length, bounds, buckets, alphabetSize);
        InduceS(text, sa, length, bounds, buckets, alphabetSize);
        ArrayPool<int>.Shared.Return(buckets);
        ArrayPool<int>.Shared.Return(bounds);
    }

    /// <summary>Sets <paramref name="types"/> to 1 for the S-suffixes and 0 for the L-suffixes, and returns the number of LMS positions.</summary>
    private static int FindLmsPositions<TText>(TText text, int length, byte[] types, Span<int> lms)
        where TText : struct, IText
    {
        var count = 0;
        var next = text[length - 1];
        var nextType = 1;
        types[length - 1] = 1;
        for (var i = length - 2; i >= 0; i--)
        {
            var current = text[i];
            var type = (current < next ? 1 : 0) | ((current == next ? 1 : 0) & nextType);
            types[i] = (byte)type;
            lms[count] = i + 1;
            count += nextType & ~type;
            next = current;
            nextType = type;
        }

        return count;
    }

    private static bool AreEqual<TText>(TText text, int position1, int position2, int length)
        where TText : struct, IText
    {
        for (var i = 0; i < length; i++)
        {
            if (text[position1 + i] != text[position2 + i])
                return false;
        }

        return true;
    }

    /// <summary>Computes the bounds of the buckets of the symbols: the bucket of the symbol <c>c</c> is <c>[bounds[c], bounds[c + 1])</c>.</summary>
    private static void CountSymbols<TText>(TText text, int length, int[] bounds, int alphabetSize)
        where TText : struct, IText
    {
        bounds.AsSpan(0, alphabetSize + 1).Clear();
        for (var i = 0; i < length; i++)
        {
            bounds[text[i] + 1]++;
        }

        for (var i = 0; i < alphabetSize; i++)
        {
            bounds[i + 1] += bounds[i];
        }
    }

    private static void GetBuckets(int[] bounds, int[] buckets, int alphabetSize, bool end) => bounds.AsSpan(end ? 1 : 0, alphabetSize).CopyTo(buckets);

    /// <summary>Induces the order of the L-suffixes from the one of the LMS suffixes.</summary>
    private static void InduceL<TText>(TText text, int[] sa, int length, int[] bounds, int[] buckets, int alphabetSize)
        where TText : struct, IText
    {
        GetBuckets(bounds, buckets, alphabetSize, end: false);
        for (var i = 0; i < length; i++)
        {
            var j = sa[i] - 1;
            if (j < 0)
                continue;

            // The suffix j + 1 is an L-suffix or an LMS one. In both cases, the suffix j is an L-suffix when its first symbol is
            // not smaller. An S-suffix keeps the item as it is: its bucket is not the last one, so the item exists.
            var symbol = text[j];
            var isL = symbol >= text[j + 1];
            ref var bucket = ref buckets[symbol];
            var index = bucket;
            ref var item = ref sa[index];
            item = isL ? j : item;
            bucket = isL ? index + 1 : index;
        }
    }

    /// <summary>Induces the order of the S-suffixes from the one of the L-suffixes.</summary>
    private static void InduceS<TText>(TText text, int[] sa, int length, int[] bounds, int[] buckets, int alphabetSize)
        where TText : struct, IText
    {
        GetBuckets(bounds, buckets, alphabetSize, end: true);
        for (var i = length - 1; i >= 0; i--)
        {
            var j = sa[i] - 1;
            if (j < 0)
                continue;

            // When the symbols are equal, the suffix j has the type of the suffix j + 1, which is an S-suffix when its item is
            // among those already added to the end of the bucket
            var symbol = text[j];
            var next = text[j + 1];
            ref var bucket = ref buckets[symbol];
            var index = bucket;
            var isS = (symbol < next) | ((symbol == next) & (index <= i));
            ref var item = ref sa[index - 1];
            item = isS ? j : item;
            bucket = isS ? index - 1 : index;
        }
    }
}
