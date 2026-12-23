using System.Buffers;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Meziantou.Framework;

public static partial class StringSearchUtilities
{
    /// <summary>Compute the <see href="http://en.wikipedia.org/wiki/Hamming_distance">Hamming distance</see>.</summary>
    /// <param name="word1"> The first word.</param>
    /// <param name="word2"> The second word.</param>
    /// <returns> The hamming distance.</returns>
    public static uint Hamming(uint word1, uint word2)
    {
        return (uint)BitOperations.PopCount(word1 ^ word2);
    }

    /// <summary>Compute the <see href="http://en.wikipedia.org/wiki/Hamming_distance">Hamming distance</see>.</summary>
    /// <param name="word1">The first word.</param>
    /// <param name="word2">The second word.</param>
    /// <exception cref="ArgumentException">Lists must have the same length.</exception>
    /// <returns> The hamming distance.</returns>
    public static int Hamming(string word1, string word2)
    {
        ArgumentNullException.ThrowIfNull(word1);
        ArgumentNullException.ThrowIfNull(word2);

        if (word1.Length != word2.Length)
            throw new ArgumentException("Strings must have the same length.", nameof(word2));

        var result = 0;
        for (var i = 0; i < word1.Length; i++)
        {
            if (word1[i] != word2[i])
            {
                result++;
            }
        }

        return result;
    }

    /// <summary>Compute the <see href="http://en.wikipedia.org/wiki/Hamming_distance">Hamming distance</see>.</summary>
    /// <typeparam name="T">Type of elements.</typeparam>
    /// <param name="word1">The first list.</param>
    /// <param name="word2">The second most.</param>
    /// <exception cref="ArgumentException">Lists must have the same length.</exception>
    /// <returns> The hamming distance.</returns>
    public static int Hamming<T>(IEnumerable<T> word1, IEnumerable<T> word2)
        where T : notnull
    {
        ArgumentNullException.ThrowIfNull(word1);
        ArgumentNullException.ThrowIfNull(word2);

        var result = 0;

        using var enumerator1 = word1.GetEnumerator();
        using var enumerator2 = word2.GetEnumerator();
        var comparer = EqualityComparer<T>.Default;

        while (true)
        {
            var firstMoveNext = enumerator1.MoveNext();
            var secondMoveNext = enumerator2.MoveNext();
            if (firstMoveNext != secondMoveNext)
                throw new ArgumentException("Lists must have the same length.", nameof(word2));

            if (!firstMoveNext)
                break;

            if (!comparer.Equals(enumerator1.Current, enumerator2.Current))
            {
                result++;
            }
        }

        return result;
    }

    /// <summary>Compute the <see href="http://en.wikipedia.org/wiki/Hamming_distance">Hamming distance</see>.</summary>
    /// <param name="word1"> The first word.</param>
    /// <param name="word2"> The second word.</param>
    /// <returns> The Levenshtein distance.</returns>
    public static int Levenshtein(string word1, string word2)
    {
        ArgumentNullException.ThrowIfNull(word1);
        ArgumentNullException.ThrowIfNull(word2);

        return Levenshtein(word1.AsSpan(), word2.AsSpan());
    }

    /// <summary>Compute the <see href="http://en.wikipedia.org/wiki/Levenshtein_distance">Levenshtein distance</see>.</summary>
    /// <param name="word1">The first word.</param>
    /// <param name="word2">The second word.</param>
    /// <returns>The Levenshtein distance.</returns>
    public static int Levenshtein(ReadOnlySpan<char> word1, ReadOnlySpan<char> word2)
    {
        return LevenshteinCore(word1, word2, maxDistance: null);
    }

    /// <summary>Compute the <see href="http://en.wikipedia.org/wiki/Levenshtein_distance">Levenshtein distance</see> with a maximum distance threshold.</summary>
    /// <param name="word1">The first word.</param>
    /// <param name="word2">The second word.</param>
    /// <param name="maxDistance">Maximum accepted distance. If the computed distance is greater, this method returns <c>maxDistance + 1</c>.</param>
    /// <returns>The Levenshtein distance, or <c>maxDistance + 1</c> when the distance is greater than <paramref name="maxDistance"/>.</returns>
    public static int Levenshtein(ReadOnlySpan<char> word1, ReadOnlySpan<char> word2, int maxDistance)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxDistance);

        return LevenshteinCore(word1, word2, maxDistance);
    }

    /// <summary>Compute Levenshtein distance between one word and multiple candidates.</summary>
    /// <param name="word">Word used as reference.</param>
    /// <param name="candidates">Candidate words.</param>
    /// <param name="maxDegreeOfParallelism">Maximum number of worker threads, or <c>-1</c> for default.</param>
    /// <returns>An array containing one distance per candidate.</returns>
    public static int[] LevenshteinBatch(string word, IReadOnlyList<string> candidates, int maxDegreeOfParallelism = -1)
    {
        ArgumentNullException.ThrowIfNull(word);
        ArgumentNullException.ThrowIfNull(candidates);

        if (maxDegreeOfParallelism is 0 or < -1)
            throw new ArgumentOutOfRangeException(nameof(maxDegreeOfParallelism));

        for (var i = 0; i < candidates.Count; i++)
        {
            if (candidates[i] is null)
                throw new ArgumentException("Candidates cannot contain null values.", nameof(candidates));
        }

        var results = new int[candidates.Count];
        if (results.Length is 0)
        {
            return results;
        }

        var parallelOptions = new ParallelOptions();
        if (maxDegreeOfParallelism > 0)
        {
            parallelOptions.MaxDegreeOfParallelism = maxDegreeOfParallelism;
        }

        Parallel.For(0, candidates.Count, parallelOptions, i =>
        {
            results[i] = Levenshtein(word, candidates[i]);
        });

        return results;
    }

    private static int LevenshteinCore(ReadOnlySpan<char> word1, ReadOnlySpan<char> word2, int? maxDistance)
    {
        if (word1.SequenceEqual(word2))
        {
            return 0;
        }

        var commonPrefixLength = GetCommonPrefixLength(word1, word2);
        word1 = word1[commonPrefixLength..];
        word2 = word2[commonPrefixLength..];

        var commonSuffixLength = CommonSuffixLength(word1, word2);
        if (commonSuffixLength > 0)
        {
            word1 = word1[..^commonSuffixLength];
            word2 = word2[..^commonSuffixLength];
        }

        if (word1.Length is 0)
        {
            return CapDistance(word2.Length, maxDistance);
        }

        if (word2.Length is 0)
        {
            return CapDistance(word1.Length, maxDistance);
        }

        if (word2.Length > word1.Length)
        {
            var temp = word1;
            word1 = word2;
            word2 = temp;
        }

        if (maxDistance is int boundedDistance && (word1.Length - word2.Length > boundedDistance))
        {
            return boundedDistance + 1;
        }

        if (word2.Length <= 64)
        {
            var distance = LevenshteinMyers64(word1, word2);
            if (maxDistance is int myersBoundedDistance && distance > myersBoundedDistance)
            {
                return myersBoundedDistance + 1;
            }

            return distance;
        }

        if (maxDistance is 0)
            return 1;

        // The distance never exceeds the length of the longest word, so a larger bound is the same as no bound
        return LevenshteinMyersBlocks(word1, word2, Math.Min(maxDistance ?? int.MaxValue, word1.Length));
    }

    internal static int GetCommonPrefixLength(ReadOnlySpan<char> word1, ReadOnlySpan<char> word2) => word1.CommonPrefixLength(word2);

    private static int CommonSuffixLength(ReadOnlySpan<char> word1, ReadOnlySpan<char> word2)
    {
        var minLength = Math.Min(word1.Length, word2.Length);
        if (minLength is 0)
        {
            return 0;
        }

        var suffixLength = 0;
        while (suffixLength < minLength && word1[^(suffixLength + 1)] == word2[^(suffixLength + 1)])
        {
            suffixLength++;
        }

        return suffixLength;
    }

    private static int LevenshteinMyers64(ReadOnlySpan<char> word1, ReadOnlySpan<char> word2)
    {
        if (word2.Length is 0)
            return word1.Length;

        Debug.Assert(word2.Length <= 64, "This method is only valid for word2 with length less than or equal to 64.");

        return Ascii.IsValid(word2)
            ? LevenshteinMyers64Ascii(word1, word2)
            : LevenshteinMyers64Unicode(word1, word2);
    }

    private static int LevenshteinMyers64Ascii(ReadOnlySpan<char> word1, ReadOnlySpan<char> word2)
    {
        Span<ulong> asciiPatternMasks = stackalloc ulong[128];
        for (var i = 0; i < word2.Length; i++)
        {
            asciiPatternMasks[word2[i]] |= 1UL << i;
        }

        var score = word2.Length;
        var previousPositive = ulong.MaxValue;
        var previousNegative = 0UL;
        var topBitMask = 1UL << (word2.Length - 1);

        foreach (var c in word1)
        {
            var equalMask = c < 128 ? asciiPatternMasks[c] : 0UL;
            var xVector = equalMask | previousNegative;
            var xHorizontal = (((equalMask & previousPositive) + previousPositive) ^ previousPositive) | equalMask;
            var positiveHorizontal = previousNegative | ~(xHorizontal | previousPositive);
            var negativeHorizontal = previousPositive & xHorizontal;

            if ((positiveHorizontal & topBitMask) != 0)
            {
                score++;
            }
            else if ((negativeHorizontal & topBitMask) != 0)
            {
                score--;
            }

            positiveHorizontal = (positiveHorizontal << 1) | 1UL;
            negativeHorizontal <<= 1;

            previousPositive = negativeHorizontal | ~(xVector | positiveHorizontal);
            previousNegative = positiveHorizontal & xVector;
        }

        return score;
    }

    private static int LevenshteinMyers64Unicode(ReadOnlySpan<char> word1, ReadOnlySpan<char> word2)
    {
        var patternMasks = new Dictionary<char, ulong>(capacity: word2.Length);
        for (var i = 0; i < word2.Length; i++)
        {
            if (!patternMasks.TryGetValue(word2[i], out var mask))
            {
                mask = 0;
            }

            patternMasks[word2[i]] = mask | (1UL << i);
        }

        var score = word2.Length;
        var previousPositive = ulong.MaxValue;
        var previousNegative = 0UL;
        var topBitMask = 1UL << (word2.Length - 1);

        foreach (var c in word1)
        {
            patternMasks.TryGetValue(c, out var equalMask);
            var xVector = equalMask | previousNegative;
            var xHorizontal = (((equalMask & previousPositive) + previousPositive) ^ previousPositive) | equalMask;
            var positiveHorizontal = previousNegative | ~(xHorizontal | previousPositive);
            var negativeHorizontal = previousPositive & xHorizontal;

            if ((positiveHorizontal & topBitMask) != 0)
            {
                score++;
            }
            else if ((negativeHorizontal & topBitMask) != 0)
            {
                score--;
            }

            positiveHorizontal = (positiveHorizontal << 1) | 1UL;
            negativeHorizontal <<= 1;

            previousPositive = negativeHorizontal | ~(xVector | positiveHorizontal);
            previousNegative = positiveHorizontal & xVector;
        }

        return score;
    }

    /// <summary>
    /// The algorithm of <see cref="LevenshteinMyers64"/>, by blocks of 64 rows (Hyyrö, "A Bit-Vector Algorithm for Computing Levenshtein and
    /// Damerau Edit Distances", 2003). The rows of the matrix are the characters of <paramref name="word2"/>.
    /// </summary>
    /// <returns>The distance, or <c>maxDistance + 1</c> when the distance is greater than <paramref name="maxDistance"/>.</returns>
    private static int LevenshteinMyersBlocks(ReadOnlySpan<char> word1, ReadOnlySpan<char> word2, int maxDistance)
    {
        // The differences between the consecutive cells of the last row of the previous block, 1 bit per column
        const int StackAllocThreshold = 64;
        var wordCount = (word1.Length + 63) / 64;
        ulong[]? rentedBuffer = null;
        var buffer = wordCount * 2 <= StackAllocThreshold
            ? stackalloc ulong[StackAllocThreshold]
            : (rentedBuffer = ArrayPool<ulong>.Shared.Rent(wordCount * 2));

        try
        {
            return LevenshteinMyersBlocksCore(word1, word2, maxDistance, buffer[..wordCount], buffer.Slice(wordCount, wordCount));
        }
        finally
        {
            if (rentedBuffer is not null)
            {
                ArrayPool<ulong>.Shared.Return(rentedBuffer);
            }
        }
    }

    private static int LevenshteinMyersBlocksCore(ReadOnlySpan<char> word1, ReadOnlySpan<char> word2, int maxDistance, Span<ulong> positiveDeltas, Span<ulong> negativeDeltas)
    {
        // The first row of the matrix is 0, 1, 2, 3...
        positiveDeltas.Fill(ulong.MaxValue);
        negativeDeltas.Clear();

        var patternMasks = new PatternMasks(stackalloc ulong[PatternMasks.AsciiLength], stackalloc ulong[PatternMasks.MapLength], stackalloc char[PatternMasks.MapLength]);

        // A path whose cost is at most maxDistance only uses the cells whose column and row differ by at most maxDistance. The
        // other ones are not computed: the cells that depend on them use a value that is too high, which cannot change a
        // result that is at most maxDistance.
        var firstColumn = 0;

        // The value of the cell before the first column, in the last row of the previous block
        var firstValue = 0;
        for (var firstRow = 0; firstRow < word2.Length; firstRow += 64)
        {
            var block = word2[firstRow..Math.Min(firstRow + 64, word2.Length)];
            patternMasks.Initialize(block);

            var lastRow = firstRow + block.Length;
            var endColumn = (int)Math.Min(word1.Length, (long)lastRow + maxDistance);
            var nextFirstColumn = Math.Max(0, lastRow - maxDistance);
            var lastRowShift = block.Length - 1;

            var previousPositive = ulong.MaxValue;
            var previousNegative = 0UL;
            var value = firstValue + block.Length;
            var minValue = value;
            var nextFirstValue = value;
            for (var column = firstColumn; column < endColumn;)
            {
                // The deltas of the column are the lowest bits. Each one is replaced by the one of the last row of this block, at the other end.
                var wordIndex = column >> 6;
                var bitIndex = column & 63;
                var positive = BitOperations.RotateRight(positiveDeltas[wordIndex], bitIndex);
                var negative = BitOperations.RotateRight(negativeDeltas[wordIndex], bitIndex);
                var wordEndColumn = Math.Min(endColumn, (wordIndex + 1) << 6);
                for (; column < wordEndColumn; column++)
                {
                    var positiveIn = positive & 1;
                    var negativeIn = negative & 1;

                    var equalMask = patternMasks.Get(word1[column]);
                    var xVector = equalMask | previousNegative;
                    equalMask |= negativeIn;
                    var xHorizontal = (((equalMask & previousPositive) + previousPositive) ^ previousPositive) | equalMask;
                    var positiveHorizontal = previousNegative | ~(xHorizontal | previousPositive);
                    var negativeHorizontal = previousPositive & xHorizontal;

                    var positiveOut = (positiveHorizontal >> lastRowShift) & 1;
                    var negativeOut = (negativeHorizontal >> lastRowShift) & 1;
                    positive = BitOperations.RotateRight((positive & ~1UL) | positiveOut, 1);
                    negative = BitOperations.RotateRight((negative & ~1UL) | negativeOut, 1);

                    positiveHorizontal = (positiveHorizontal << 1) | positiveIn;
                    negativeHorizontal = (negativeHorizontal << 1) | negativeIn;
                    previousPositive = negativeHorizontal | ~(xVector | positiveHorizontal);
                    previousNegative = positiveHorizontal & xVector;

                    value += (int)positiveOut - (int)negativeOut;
                    minValue = Math.Min(minValue, value);
                    if (column + 1 == nextFirstColumn)
                    {
                        nextFirstValue = value;
                    }
                }

                // Put the bits back to their position
                var rotation = ((column - 1) & 63) + 1;
                positiveDeltas[wordIndex] = BitOperations.RotateLeft(positive, rotation);
                negativeDeltas[wordIndex] = BitOperations.RotateLeft(negative, rotation);
            }

            // The path to the last cell crosses this row, and its cost never decreases after it
            if (minValue > maxDistance)
                return maxDistance + 1;

            if (lastRow == word2.Length)
                return Math.Min(value, maxDistance + 1);

            firstColumn = nextFirstColumn;
            firstValue = nextFirstValue;
        }

        throw new UnreachableException();
    }

    /// <summary>The positions of each character in a block of at most 64 characters, 1 bit per position.</summary>
    [StructLayout(LayoutKind.Auto)]
    private ref struct PatternMasks(Span<ulong> ascii, Span<ulong> mapValues, Span<char> mapKeys)
    {
        public const int AsciiLength = 128;

        // An open-addressing hash table, with at least 2 slots per character of the block
        public const int MapLength = 128;

        private readonly Span<ulong> _ascii = ascii;
        private readonly Span<ulong> _mapValues = mapValues;
        private readonly Span<char> _mapKeys = mapKeys;
        private bool _hasNonAscii = true;

        public void Initialize(ReadOnlySpan<char> block)
        {
            Debug.Assert(block.Length <= 64);

            _ascii.Clear();
            if (_hasNonAscii)
            {
                _mapValues.Clear();
                _hasNonAscii = false;
            }

            for (var i = 0; i < block.Length; i++)
            {
                var c = block[i];
                if (c < AsciiLength)
                {
                    _ascii[c] |= 1UL << i;
                }
                else
                {
                    _hasNonAscii = true;
                    var slot = FindSlot(c);
                    _mapKeys[slot] = c;
                    _mapValues[slot] |= 1UL << i;
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly ulong Get(char c)
        {
            if (c < AsciiLength)
                return _ascii[c];

            return _hasNonAscii ? _mapValues[FindSlot(c)] : 0;
        }

        // Returns the slot of the character, or the empty slot where to add it
        private readonly int FindSlot(char c)
        {
            var slot = c & (MapLength - 1);
            while (_mapValues[slot] != 0 && _mapKeys[slot] != c)
            {
                slot = (slot + 1) & (MapLength - 1);
            }

            return slot;
        }
    }

    private static int CapDistance(int distance, int? maxDistance)
    {
        if (maxDistance is int boundedDistance && distance > boundedDistance)
        {
            return boundedDistance + 1;
        }

        return distance;
    }
}
