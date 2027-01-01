using System.Buffers;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

// Compiled into Meziantou.Framework.Compression and Meziantou.Framework.Imaging, internal to each, in the namespace of each library.
#if MEZIANTOU_FRAMEWORK_IMAGING
namespace Meziantou.Framework.Imaging.Internals.Deflate;
#else
namespace Meziantou.Framework.Compression.Internals.Deflate;
#endif

/// <summary>
/// Splits a segment, made of units, into the blocks whose estimated sizes are the smallest. The sizes of all the blocks that end
/// with a unit are estimated at once, symbol by symbol: a symbol costs nothing for the blocks that start after its last use.
/// </summary>
internal sealed class DeflateBlockSplitter : IDisposable
{
    // The size of the description of the Huffman codes, estimated from the number of symbols used
    private const float HeaderBits = 60f;
    private const float HeaderBitsPerSymbol = 3.6f;

    /// <summary>The value of <c>count * log2(count)</c> for the smallest counts.</summary>
    private static readonly float[] WeightedLogs = CreateWeightedLogs();

    private readonly int _stride;

    /// <summary>For each symbol, the number of times it is used before the end of each unit, from 0 before the first unit.</summary>
    private readonly int[] _counts;

    /// <summary>The number of symbols of the 2 alphabets before the end of each unit.</summary>
    private readonly int[] _literalTotals;
    private readonly int[] _distanceTotals;

    /// <summary>For each symbol, the last unit that uses it, from 1, or 0.</summary>
    private readonly int[] _lastUnits = new int[DeflateSymbolCounts.Length];

    /// <summary>The estimated size of the best blocks up to the end of each unit, and the start of the last one.</summary>
    private readonly float[] _bits;
    private readonly int[] _starts;

    // By start of block: the sums of the 2 alphabets, and the number of symbols whose last unit is the one that follows
    private readonly float[] _literalSums;
    private readonly float[] _distanceSums;
    private readonly int[] _literalUses;
    private readonly int[] _distanceUses;
    private bool _disposed;

    public DeflateBlockSplitter(int maxUnitCount)
    {
        _stride = maxUnitCount + 1;
        _counts = ArrayPool<int>.Shared.Rent(_stride * DeflateSymbolCounts.Length);
        _literalTotals = new int[_stride];
        _distanceTotals = new int[_stride];
        _bits = new float[_stride];
        _starts = new int[_stride];
        _literalSums = new float[_stride];
        _distanceSums = new float[_stride];
        _literalUses = new int[_stride];
        _distanceUses = new int[_stride];
        for (var symbol = 0; symbol < DeflateSymbolCounts.Length; symbol++)
        {
            _counts[symbol * _stride] = 0;
        }
    }

    /// <summary>Gets the number of units.</summary>
    public int UnitCount { get; private set; }

    /// <summary>Gets the estimated size of the best blocks, in bits, without the extra bits of the symbols.</summary>
    public float EstimatedBits => _bits[UnitCount];

    /// <summary>Removes the units.</summary>
    public void Clear()
    {
        UnitCount = 0;
        Array.Clear(_lastUnits);
    }

    /// <summary>Adds a unit.</summary>
    /// <param name="counts">The counts of the symbols from the start of the segment to the end of the unit, less than 2^24.</param>
    public void AddUnit(ReadOnlySpan<int> counts)
    {
        var unit = ++UnitCount;
        for (var symbol = 0; symbol < DeflateSymbolCounts.Length; symbol++)
        {
            var count = counts[symbol];
            var index = (symbol * _stride) + unit;
            _counts[index] = count;
            if (count != _counts[index - 1])
            {
                _lastUnits[symbol] = unit;
            }
        }

        _literalTotals[unit] = Sum(counts[..DeflateConstants.LiteralLengthSymbolCount]);
        _distanceTotals[unit] = Sum(counts.Slice(DeflateConstants.LiteralLengthSymbolCount, DeflateConstants.DistanceSymbolCount));
        ChooseLastBlock(unit);

        static int Sum(ReadOnlySpan<int> counts)
        {
            var total = 0;
            foreach (var count in counts)
            {
                total += count;
            }

            return total;
        }
    }

    /// <summary>Gets the counts of the symbols of a range of units.</summary>
    public void GetCounts(int startUnit, int endUnit, Span<int> counts)
    {
        for (var symbol = 0; symbol < counts.Length; symbol++)
        {
            counts[symbol] = _counts[(symbol * _stride) + endUnit] - _counts[(symbol * _stride) + startUnit];
        }
    }

    /// <summary>Gets the blocks: each item is the number of units before the end of the block that starts after this number of units.</summary>
    public ReadOnlySpan<int> GetBlockEnds()
    {
        // The splits are known from the last one: reverse the links, in the same array
        var starts = _starts;
        var next = UnitCount;
        for (var i = starts[next]; next != 0;)
        {
            (starts[i], i, next) = (next, starts[i], i);
        }

        return starts;
    }

    /// <summary>Chooses where the block that ends with a unit starts: the first start that gives the smallest size.</summary>
    private void ChooseLastBlock(int end)
    {
        var literalSums = _literalSums.AsSpan(0, end);
        var distanceSums = _distanceSums.AsSpan(0, end);
        literalSums.Clear();
        distanceSums.Clear();
        Array.Clear(_literalUses);
        Array.Clear(_distanceUses);
        AddSymbols(0, DeflateConstants.LiteralLengthSymbolCount, end, literalSums, _literalUses);
        AddSymbols(DeflateConstants.LiteralLengthSymbolCount, DeflateSymbolCounts.Length, end, distanceSums, _distanceUses);

        // From the last start: the symbols used after a start are also used after the previous ones
        var literalUses = 0;
        var distanceUses = 0;
        var bestBits = float.MaxValue;
        for (var start = end - 1; start >= 0; start--)
        {
            literalUses += _literalUses[start + 1];
            distanceUses += _distanceUses[start + 1];
            var bits = _bits[start] + (HeaderBits
                + GetBits(_literalTotals[end] - _literalTotals[start], literalSums[start], literalUses)
                + GetBits(_distanceTotals[end] - _distanceTotals[start], distanceSums[start], distanceUses));
            if (bits <= bestBits)
            {
                bestBits = bits;
                _starts[end] = start;
            }
        }

        _bits[end] = bestBits;
    }

    /// <summary>Estimates the size of the symbols of an alphabet, without their extra bits: they do not depend on the split.</summary>
    private static float GetBits(int total, float sum, int uses)
        => total == 0 ? 0 : GetWeightedLog(total) - sum + (uses * HeaderBitsPerSymbol);

    /// <summary>Adds the weighted logarithms of the counts of each symbol, in the order of the symbols, for each start before <paramref name="end"/>.</summary>
    private void AddSymbols(int firstSymbol, int endSymbol, int end, Span<float> sums, int[] uses)
    {
        for (var symbol = firstSymbol; symbol < endSymbol; symbol++)
        {
            var lastUnit = _lastUnits[symbol];
            if (lastUnit == 0)
                continue;

            uses[lastUnit]++;
            var starts = _counts.AsSpan(symbol * _stride, lastUnit);
            var endCount = _counts[(symbol * _stride) + end];

            // The counts decrease when the start increases: the largest ones, which are not in the table, are the first ones
            var i = 0;
            for (; i < starts.Length && endCount - starts[i] >= WeightedLogs.Length; i++)
            {
                sums[i] += GetWeightedLog(endCount - starts[i]);
            }

            AddWeightedLogs(starts[i..], endCount, sums[i..]);
        }
    }

    /// <summary>Adds the weighted logarithms of counts that are in the table.</summary>
    private static void AddWeightedLogs(ReadOnlySpan<int> starts, int endCount, Span<float> sums)
    {
        Debug.Assert(starts.Length <= sums.Length);
        unsafe
        {
            ref var start = ref MemoryMarshal.GetReference(starts);
            ref var sum = ref MemoryMarshal.GetReference(sums);
            ref var logs = ref MemoryMarshal.GetArrayDataReference(WeightedLogs);
            for (nint i = 0; i < starts.Length; i++)
            {
                Debug.Assert((uint)(endCount - Unsafe.Add(ref start, i)) < (uint)WeightedLogs.Length);
                Unsafe.Add(ref sum, i) += Unsafe.Add(ref logs, endCount - Unsafe.Add(ref start, i));
            }
        }
    }

    private static float GetWeightedLog(int count) => (uint)count < (uint)WeightedLogs.Length ? WeightedLogs[count] : count * DeflateMath.Log2Single(count);

    private static float[] CreateWeightedLogs()
    {
        var result = new float[1 << 12];
        for (var i = 1; i < result.Length; i++)
        {
            result[i] = i * DeflateMath.Log2Single(i);
        }

        return result;
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            ArrayPool<int>.Shared.Return(_counts);
        }
    }
}
