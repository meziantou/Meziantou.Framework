using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The values of the samples of a block and the groups of close values that its palettes are made from: the encoder
/// evaluates the palettes of 8 to 2 colors of a block, whose groups are found together, since the ones of a size are the
/// ones of the next size with two of them joined.
/// </summary>
internal sealed class Av1PaletteStatistics
{
    /// <summary>The largest number of values of the luma samples of a block.</summary>
    public const int MaxValues = 256;

    /// <summary>The largest number of pairs of values of the chroma samples of a block.</summary>
    public const int MaxPairs = 64;

    private const int Stride = 64;

    private readonly uint[] _values = new uint[MaxValues];
    private readonly int[] _counts = new int[MaxValues];

    // The position in the values of the value of each sample, and the group of each value for each number of groups
    private readonly byte[] _positions = new byte[Stride * Stride];
    private readonly byte[] _groups = new byte[(Av1Constants.PaletteColors + 1) * MaxValues];

    // The position of each luma value among the values found so far plus 1, or 0. Empty between two blocks
    private readonly ushort[] _lookup = new ushort[1 << 12];
    private int _count;

    /// <summary>Gets the values of the samples in increasing order: U in the 16 high bits and V in the others for a pair.</summary>
    public ReadOnlySpan<uint> Values => _values.AsSpan(0, _count);

    /// <summary>Gets the number of samples of each value.</summary>
    public ReadOnlySpan<int> Counts => _counts.AsSpan(0, _count);

    /// <summary>Gets the group of each value, when they are in <paramref name="size"/> groups.</summary>
    public ReadOnlySpan<byte> GetGroups(int size) => _groups.AsSpan(size * MaxValues, _count);

    /// <summary>
    /// Counts the values of the luma samples of a block of at most 64x64 samples. Returns whether there are 2 to
    /// <paramref name="maxCount"/> of them.
    /// </summary>
    public bool CountValues(ReadOnlySpan<ushort> samples, int stride, int width, int height, int maxCount)
    {
        var lookup = _lookup.AsSpan();
        var count = 0;
        var isComplete = true;
        for (var y = 0; y < height && isComplete; y++)
        {
            foreach (var sample in samples.Slice(y * stride, width))
            {
                int index = lookup[sample];
                if (index is 0)
                {
                    if (count == maxCount)
                    {
                        isComplete = false;
                        break;
                    }

                    _values[count] = sample;
                    _counts[count] = 0;
                    index = ++count;
                    lookup[sample] = (ushort)index;
                }

                _counts[index - 1]++;
            }
        }

        var values = _values.AsSpan(0, count);
        var isPalette = isComplete && count >= 2;
        if (isPalette)
        {
            _count = count;
            values.Sort(_counts.AsSpan(0, count));
            for (var i = 0; i < values.Length; i++)
            {
                lookup[(int)values[i]] = (ushort)i;
            }

            for (var y = 0; y < height; y++)
            {
                var row = samples.Slice(y * stride, width);
                var positions = _positions.AsSpan(y * Stride, width);
                for (var x = 0; x < row.Length; x++)
                {
                    positions[x] = (byte)lookup[row[x]];
                }
            }
        }

        foreach (var value in values)
        {
            lookup[(int)value] = 0;
        }

        return isPalette;
    }

    /// <summary>
    /// Counts the pairs of values of the chroma samples of a block of at most 64x64 samples. Returns whether there are 2 to
    /// <paramref name="maxCount"/> of them.
    /// </summary>
    public bool CountPairs(ReadOnlySpan<ushort> samplesU, ReadOnlySpan<ushort> samplesV, int stride, int width, int height, int maxCount)
    {
        var count = 0;
        var index = 0;
        var previous = uint.MaxValue;
        for (var y = 0; y < height; y++)
        {
            var rowU = samplesU.Slice(y * stride, width);
            var rowV = samplesV.Slice(y * stride, width);
            var positions = _positions.AsSpan(y * Stride, width);
            for (var x = 0; x < rowU.Length; x++)
            {
                var value = ((uint)rowU[x] << 16) | rowV[x];
                if (value != previous)
                {
                    previous = value;
                    index = _values.AsSpan(0, count).IndexOf(value);
                    if (index < 0)
                    {
                        if (count == maxCount)
                            return false;

                        index = count++;
                        _values[index] = value;
                        _counts[index] = 0;
                    }
                }

                _counts[index]++;
                positions[x] = (byte)index;
            }
        }

        if (count < 2)
            return false;

        _count = count;
        Span<byte> order = stackalloc byte[MaxPairs];
        Span<byte> ranks = stackalloc byte[MaxPairs];
        Span<int> counts = stackalloc int[MaxPairs];
        order = order[..count];
        for (var i = 0; i < order.Length; i++)
        {
            order[i] = (byte)i;
            counts[i] = _counts[i];
        }

        _values.AsSpan(0, count).Sort(order);
        for (var i = 0; i < order.Length; i++)
        {
            ranks[order[i]] = (byte)i;
            _counts[i] = counts[order[i]];
        }

        for (var y = 0; y < height; y++)
        {
            foreach (ref var position in _positions.AsSpan(y * Stride, width))
            {
                position = ranks[position];
            }
        }

        return true;
    }

    /// <summary>Gets the group of each sample from the one of each value, in rows of 64 samples.</summary>
    public void GetColorMap(ReadOnlySpan<byte> groups, Span<byte> colorMap, int width, int height)
    {
        for (var y = 0; y < height; y++)
        {
            var positions = _positions.AsSpan(y * Stride, width);
            var row = colorMap.Slice(y * Stride, width);
            for (var x = 0; x < row.Length; x++)
            {
                row[x] = groups[positions[x]];
            }
        }
    }

    /// <summary>
    /// Divides the values into at most 8 groups of consecutive values, down to <paramref name="minSize"/>: every value is a
    /// group, then the two neighbors whose union adds the least squared error are joined, until there are
    /// <paramref name="minSize"/> groups.
    /// </summary>
    public void GroupValues(int minSize)
    {
        var size = _count;
        Span<long> sums = stackalloc long[MaxValues];
        Span<long> weights = stackalloc long[MaxValues];
        Span<int> ends = stackalloc int[MaxValues];
        Span<double> errors = stackalloc double[MaxValues];
        for (var i = 0; i < size; i++)
        {
            sums[i] = (long)_values[i] * _counts[i];
            weights[i] = _counts[i];
            ends[i] = i + 1;
        }

        for (var i = 0; i < size - 1; i++)
        {
            errors[i] = GetUnionError(sums, weights, i);
        }

        while (true)
        {
            if (size <= Av1Constants.PaletteColors)
            {
                var groups = _groups.AsSpan(size * MaxValues, _count);
                var start = 0;
                for (var group = 0; group < size; group++)
                {
                    groups[start..ends[group]].Fill((byte)group);
                    start = ends[group];
                }
            }

            if (size <= minSize)
                return;

            // The rounding of the errors is far below the margin: the unions that may have the least error are compared exactly
            var lowest = double.MaxValue;
            foreach (var error in errors[..(size - 1)])
            {
                lowest = Math.Min(lowest, error);
            }

            var limit = lowest * (1 + 1e-12);
            var best = -1;
            for (var i = 0; i < size - 1; i++)
            {
                if (errors[i] <= limit && (best < 0 || IsLowerUnionError(sums, weights, i, best)))
                    best = i;
            }

            sums[best] += sums[best + 1];
            weights[best] += weights[best + 1];
            ends[best] = ends[best + 1];
            var count = size - best - 2;
            sums.Slice(best + 2, count).CopyTo(sums[(best + 1)..]);
            weights.Slice(best + 2, count).CopyTo(weights[(best + 1)..]);
            ends.Slice(best + 2, count).CopyTo(ends[(best + 1)..]);
            errors.Slice(best + 1, count).CopyTo(errors[best..]);
            size--;
            if (best > 0)
                errors[best - 1] = GetUnionError(sums, weights, best - 1);

            if (best < size - 1)
                errors[best] = GetUnionError(sums, weights, best);
        }
    }

    // The error that joining a group and the next one adds: the product of their weights over their sum, times the square of
    // the distance of their means
    private static double GetUnionError(ReadOnlySpan<long> sums, ReadOnlySpan<long> weights, int i)
    {
        double difference = (sums[i] * weights[i + 1]) - (sums[i + 1] * weights[i]);
        double denominator = weights[i] * weights[i + 1] * (weights[i] + weights[i + 1]);
        return difference * difference / denominator;
    }

    // Whether joining a group and the next one adds less error than joining another group and its next one: compared as
    // fractions with a common denominator, in integers
    private static bool IsLowerUnionError(ReadOnlySpan<long> sums, ReadOnlySpan<long> weights, int i, int other)
    {
        var difference = (Int128)((sums[i] * weights[i + 1]) - (sums[i + 1] * weights[i]));
        var denominator = weights[i] * weights[i + 1] * (weights[i] + weights[i + 1]);
        var otherDifference = (Int128)((sums[other] * weights[other + 1]) - (sums[other + 1] * weights[other]));
        var otherDenominator = weights[other] * weights[other + 1] * (weights[other] + weights[other + 1]);
        return difference * difference * otherDenominator < otherDifference * otherDifference * denominator;
    }

    /// <summary>
    /// Divides the pairs of values into at most 8 groups, down to <paramref name="minSize"/>, like <see cref="GroupValues"/>:
    /// the two groups whose union adds the least squared error are joined, whichever they are, since the pairs have no order.
    /// </summary>
    public void GroupPairs(int minSize)
    {
        // The means have 4 fractional bits: 16 bits for samples of 12 bits, so that the error of a union, whose weight is at
        // most 64x64 samples, fits in 64 bits
        const int MeanBits = 4;
        var size = _count;
        Span<PairGroup> pairs = stackalloc PairGroup[MaxPairs];
        Span<byte> groups = stackalloc byte[MaxPairs];
        groups = groups[.._count];
        for (var i = 0; i < size; i++)
        {
            long weight = _counts[i];
            pairs[i] = new PairGroup
            {
                Weight = weight,
                SumU = (_values[i] >> 16) * weight,
                SumV = (ushort)_values[i] * weight,
                MeanU = (int)(_values[i] >> 16) << MeanBits,
                MeanV = (ushort)_values[i] << MeanBits,
            };
            groups[i] = (byte)i;
        }

        // The group after each one that it is the closest to: the first one of several
        if (size > minSize)
        {
            for (var i = 0; i < size - 1; i++)
            {
                FindClosestPair(pairs[..size], i);
            }
        }

        while (true)
        {
            if (size <= Av1Constants.PaletteColors)
                groups.CopyTo(_groups.AsSpan(size * MaxValues));

            if (size <= minSize)
                return;

            var first = 0;
            for (var i = 1; i < size - 1; i++)
            {
                if (pairs[i].Error < pairs[first].Error)
                    first = i;
            }

            // The last group takes the place of the second one
            var second = pairs[first].Closest;
            size--;
            ref var joined = ref pairs[first];
            joined.SumU += pairs[second].SumU;
            joined.SumV += pairs[second].SumV;
            joined.Weight += pairs[second].Weight;
            joined.MeanU = (int)((joined.SumU << MeanBits) / joined.Weight);
            joined.MeanV = (int)((joined.SumV << MeanBits) / joined.Weight);
            pairs[second] = pairs[size];
            foreach (ref var group in groups)
            {
                if (group == second)
                {
                    group = (byte)first;
                }
                else if (group == size)
                {
                    group = (byte)second;
                }
            }

            for (var i = 0; i < size - 1; i++)
            {
                ref var pair = ref pairs[i];
                if (i == first || i == second || pair.Closest == first || pair.Closest == second || pair.Closest == size)
                {
                    FindClosestPair(pairs[..size], i);
                    continue;
                }

                if (i < first)
                    UpdateClosestPair(pairs, i, first);

                if (i < second && second < size)
                    UpdateClosestPair(pairs, i, second);
            }
        }
    }

    private static void FindClosestPair(Span<PairGroup> pairs, int i)
    {
        ref var pair = ref pairs[i];
        pair.Error = long.MaxValue;
        pair.Closest = i + 1;
        for (var j = i + 1; j < pairs.Length; j++)
        {
            var error = GetUnionError(pair, pairs[j]);
            if (error < pair.Error)
                (pair.Error, pair.Closest) = (error, j);
        }
    }

    private static void UpdateClosestPair(Span<PairGroup> pairs, int i, int j)
    {
        ref var pair = ref pairs[i];
        var error = GetUnionError(pair, pairs[j]);
        if (error < pair.Error || (error == pair.Error && j < pair.Closest))
            (pair.Error, pair.Closest) = (error, j);
    }

    private static long GetUnionError(in PairGroup first, in PairGroup second)
    {
        long differenceU = first.MeanU - second.MeanU;
        long differenceV = first.MeanV - second.MeanV;
        return first.Weight * second.Weight * ((differenceU * differenceU) + (differenceV * differenceV)) / (first.Weight + second.Weight);
    }

    [StructLayout(LayoutKind.Auto)]
    private struct PairGroup
    {
        public long SumU;
        public long SumV;
        public long Weight;
        public long Error;
        public int MeanU;
        public int MeanV;
        public int Closest;
    }
}
