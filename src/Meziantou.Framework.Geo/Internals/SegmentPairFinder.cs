using System.Buffers;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Geo.Internals;

/// <summary>Finds the pairs of segments that are near each other, without a test of every pair whose bounds overlap.</summary>
/// <remarks>
/// <para>
/// The abscissas are cut in slabs by the ends of the segments, and the slabs are the leaves of a binary tree. A segment is
/// cut in the few nodes of the tree that it crosses from side to side. In such a slab, the segments that cross it and do
/// not meet are sorted from bottom to top: a tree of the strips between groups of them finds the ones that are near another
/// segment. Segments that are long, parallel and close to each other are apart in the slabs, whatever their direction,
/// although their bounds overlap.
/// </para>
/// <para>
/// The time is about n log²(n) for n segments, plus the time of the visits. The segments that share an end are near each other.
/// </para>
/// </remarks>
/// <param name="items">The segments. When some are in the second set, only the pairs of a segment of each set are visited.</param>
/// <param name="reach">The distance under which two segments are near each other. It must be larger than the rounding errors of the coordinates.</param>
/// <param name="visitor">The visitor of the pairs.</param>
/// <param name="cancellationToken">A token to cancel the search.</param>
internal sealed class SegmentPairFinder<TVisitor>(SegmentPairFinder<TVisitor>.Item[] items, double reach, TVisitor visitor, CancellationToken cancellationToken)
    where TVisitor : struct, ISegmentPairVisitor
{
    /// <summary>The number of segments under which every pair is tested.</summary>
    private const int MinCountToSplit = 8;

    /// <summary>The number of tests in a slab under which a tree of strips is not worth being built.</summary>
    private const int MinTestsToIndex = 64;

    private readonly bool _hasTwoSets = Array.Exists(items, item => item.IsSecondSet);
    private double[] _bounds = [];
    private int _operations;

    /// <summary>Gets the visitor, with its state after the search.</summary>
    public TVisitor Visitor => visitor;

    /// <summary>Visits the pairs.</summary>
    /// <returns><see langword="false"/> when the visitor asked to stop.</returns>
    public bool Run()
    {
        if (items.Length < 2)
            return true;

        var bounds = new double[items.Length * 2];
        for (var i = 0; i < items.Length; i++)
        {
            bounds[2 * i] = items[i].X0 - reach;
            bounds[(2 * i) + 1] = items[i].X1 + reach;
        }

        Array.Sort(bounds);
        var count = 1;
        for (var i = 1; i < bounds.Length; i++)
        {
            if (bounds[i] != bounds[count - 1])
            {
                bounds[count++] = bounds[i];
            }
        }

        _bounds = bounds;
        for (var i = 0; i < items.Length; i++)
        {
            ref var item = ref items[i];
            item.Start = Array.BinarySearch(bounds, 0, count, item.X0 - reach);
            item.End = Array.BinarySearch(bounds, 0, count, item.X1 + reach);
        }

        var all = new int[items.Length];
        for (var i = 0; i < all.Length; i++)
        {
            all[i] = i;
        }

        return VisitSlab(0, count - 1, all);
    }

    /// <summary>Visits the pairs that are near each other in a slab, given the segments that may be in it.</summary>
    private bool VisitSlab(int start, int end, ReadOnlySpan<int> candidates)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var buffer = ArrayPool<int>.Shared.Rent(candidates.Length);
        try
        {
            // The segments that cross the slab from side to side are at the start of the buffer, the other ones at its end
            var longCount = 0;
            var shortStart = candidates.Length;
            foreach (var index in candidates)
            {
                ref readonly var item = ref items[index];
                if (item.Start >= end || item.End <= start)
                    continue;

                if (item.Start <= start && item.End >= end)
                {
                    buffer[longCount++] = index;
                }
                else
                {
                    buffer[--shortStart] = index;
                }
            }

            var shorts = buffer.AsSpan(shortStart, candidates.Length - shortStart);
            if (longCount > 0 && !VisitLong(start, end, buffer.AsSpan(0, longCount), shorts))
                return false;

            if (shorts.Length <= MinCountToSplit)
                return VisitAll(start, end, shorts);

            var middle = (start + end) >>> 1;
            return VisitSlab(start, middle, shorts) && VisitSlab(middle, end, shorts);
        }
        finally
        {
            ArrayPool<int>.Shared.Return(buffer);
        }
    }

    /// <summary>Visits every pair of a few segments that do not cross the slab from side to side.</summary>
    private bool VisitAll(int start, int end, ReadOnlySpan<int> indexes)
    {
        for (var i = 1; i < indexes.Length; i++)
        {
            for (var j = 0; j < i; j++)
            {
                if (!Visit(indexes[i], indexes[j], start, end))
                    return false;
            }
        }

        return true;
    }

    /// <summary>Visits the pairs of a segment that crosses the slab from side to side and of any other segment of the slab.</summary>
    private bool VisitLong(int start, int end, Span<int> longs, ReadOnlySpan<int> shorts)
    {
        var left = _bounds[start];
        var right = _bounds[end];
        if ((long)longs.Length * (longs.Length + shorts.Length) <= MinTestsToIndex)
        {
            for (var i = 0; i < longs.Length; i++)
            {
                var strip = GetStrip(items[longs[i]], left, right);
                for (var j = 0; j < i; j++)
                {
                    if (strip.IsNear(GetStrip(items[longs[j]], left, right), left, right) && !Visit(longs[i], longs[j], start, end))
                        return false;
                }

                foreach (var other in shorts)
                {
                    if (GetPiece(items[other], left, right).IsNear(strip, left, right) && !Visit(longs[i], other, start, end))
                        return false;
                }
            }

            return true;
        }

        // Two trees of strips when there are two sets: a segment is only searched in the one of the other set
        if (!_hasTwoSets)
        {
            var tree = CreateTree(longs, left, right);
            return VisitPairsOfTree(tree, longs, start, end) && VisitTree(tree, longs, shorts, start, end);
        }

        var count = 0;
        for (var i = 0; i < longs.Length; i++)
        {
            if (!items[longs[i]].IsSecondSet)
            {
                (longs[count], longs[i]) = (longs[i], longs[count]);
                count++;
            }
        }

        var first = longs[..count];
        var second = longs[count..];
        if (first.Length > 0)
        {
            var tree = CreateTree(first, left, right);
            if (!VisitTree(tree, first, second, start, end) || !VisitTree(tree, first, shorts, start, end))
                return false;
        }

        return second.Length is 0 || VisitTree(CreateTree(second, left, right), second, shorts, start, end);
    }

    /// <summary>Creates a complete binary tree of the strips of segments, sorted from bottom to top: the children of the node i are the nodes 2i and 2i + 1.</summary>
    private Strip[] CreateTree(Span<int> indexes, double left, double right)
    {
        var keys = new double[indexes.Length];
        for (var i = 0; i < keys.Length; i++)
        {
            var strip = GetStrip(items[indexes[i]], left, right);
            keys[i] = Math.Clamp((strip.LowLeft + strip.LowRight + strip.HighLeft + strip.HighRight) / 4, strip.Min, strip.Max);
        }

        keys.AsSpan().Sort(indexes);
        var leafCount = (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)indexes.Length);
        var tree = new Strip[leafCount * 2];
        for (var i = 0; i < leafCount; i++)
        {
            tree[leafCount + i] = i < indexes.Length ? GetStrip(items[indexes[i]], left, right) : Strip.Empty;
        }

        for (var i = leafCount - 1; i > 0; i--)
        {
            tree[i] = Strip.Union(tree[2 * i], tree[(2 * i) + 1]);
        }

        return tree;
    }

    private bool VisitPairsOfTree(Strip[] tree, ReadOnlySpan<int> indexes, int start, int end)
    {
        var leafCount = tree.Length / 2;
        for (var i = 0; i < indexes.Length; i++)
        {
            // The segments after this one: the nodes on the right of its path to the root
            for (var node = leafCount + i; node > 1; node >>= 1)
            {
                if ((node & 1) == 0 && !VisitNode(tree, node + 1, indexes, indexes[i], tree[leafCount + i], start, end))
                    return false;
            }
        }

        return true;
    }

    private bool VisitTree(Strip[] tree, ReadOnlySpan<int> indexes, ReadOnlySpan<int> others, int start, int end)
    {
        foreach (var other in others)
        {
            ref readonly var item = ref items[other];
            if (_hasTwoSets && item.IsSecondSet == items[indexes[0]].IsSecondSet)
                continue;

            if (!VisitNode(tree, 1, indexes, other, GetPiece(item, _bounds[start], _bounds[end]), start, end))
                return false;
        }

        return true;
    }

    private bool VisitNode(Strip[] tree, int node, ReadOnlySpan<int> indexes, int index, in Strip piece, int start, int end)
    {
        CountOperation();
        if (!piece.IsNear(tree[node], _bounds[start], _bounds[end]))
            return true;

        var leafCount = tree.Length / 2;
        if (node >= leafCount)
            return Visit(indexes[node - leafCount], index, start, end);

        return VisitNode(tree, 2 * node, indexes, index, piece, start, end) && VisitNode(tree, (2 * node) + 1, indexes, index, piece, start, end);
    }

    private bool Visit(int first, int second, int start, int end)
    {
        CountOperation();
        if (_hasTwoSets)
        {
            if (items[first].IsSecondSet == items[second].IsSecondSet)
                return true;

            if (items[first].IsSecondSet)
            {
                (first, second) = (second, first);
            }
        }
        else if (second < first)
        {
            (first, second) = (second, first);
        }

        ref readonly var a = ref items[first];
        ref readonly var b = ref items[second];
        if (a.X0 - reach > b.X1 || b.X0 - reach > a.X1 || a.MinY - reach > b.MaxY || b.MinY - reach > a.MaxY)
            return true;

        return visitor.Visit(first, second, _bounds[start], _bounds[end]);
    }

    private void CountOperation()
    {
        if ((++_operations & 0xFFF) == 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    /// <summary>Gets what is near a segment in the part of a slab that it is in.</summary>
    private Strip GetPiece(in Item item, double left, double right) => GetStrip(item, Math.Max(left, item.X0 - reach), Math.Min(right, item.X1 + reach));

    /// <summary>Gets what is near a segment between two abscissas that it reaches.</summary>
    private Strip GetStrip(in Item item, double left, double right)
    {
        var low = item.MinY - reach;
        var high = item.MaxY + reach;
        if (item.X0 == item.X1)
            return new Strip(left, right, low, low, high, high, low, high);

        var slope = (item.Y1 - item.Y0) / (item.X1 - item.X0);
        var offset = reach * Math.Sqrt(1 + (slope * slope));

        // From the nearest end, to keep the precision
        var yLeft = item.Y0 + (slope * (left - item.X0));
        var yRight = item.Y1 + (slope * (right - item.X1));
        return new Strip(
            left,
            right,
            yLeft - offset,
            yRight - offset,
            yLeft + offset,
            yRight + offset,
            Math.Max(low, Math.Min(yLeft, yRight) - offset),
            Math.Min(high, Math.Max(yLeft, yRight) + offset));
    }

    /// <summary>A segment, from its left end to its right end.</summary>
    [StructLayout(LayoutKind.Auto)]
    public struct Item(double x0, double y0, double x1, double y1, bool isSecondSet = false)
    {
        public readonly double X0 = Math.Min(x0, x1);
        public readonly double Y0 = x0 <= x1 ? y0 : y1;
        public readonly double X1 = Math.Max(x0, x1);
        public readonly double Y1 = x0 <= x1 ? y1 : y0;
        public readonly bool IsSecondSet = isSecondSet;

        /// <summary>The indexes of the bounds of the slabs that the segment, enlarged by the reach, starts and ends at.</summary>
        public int Start;
        public int End;

        public readonly double MinY => Math.Min(Y0, Y1);

        public readonly double MaxY => Math.Max(Y0, Y1);
    }

    /// <summary>What is between two lines, given by their ordinates at two abscissas, and between two ordinates.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Strip(double Left, double Right, double LowLeft, double LowRight, double HighLeft, double HighRight, double Min, double Max)
    {
        public static Strip Empty => new(0, 0, double.PositiveInfinity, double.PositiveInfinity, double.NegativeInfinity, double.NegativeInfinity, double.PositiveInfinity, double.NegativeInfinity);

        public static Strip Union(in Strip a, in Strip b) => new(
            a.Left,
            a.Right,
            Math.Min(a.LowLeft, b.LowLeft),
            Math.Min(a.LowRight, b.LowRight),
            Math.Max(a.HighLeft, b.HighLeft),
            Math.Max(a.HighRight, b.HighRight),
            Math.Min(a.Min, b.Min),
            Math.Max(a.Max, b.Max));

        /// <summary>Gets a value indicating whether the strip of a piece of the slab meets another one, whose lines are given at the sides of the slab.</summary>
        public bool IsNear(in Strip other, double slabLeft, double slabRight)
        {
            if (!(Min <= other.Max && other.Min <= Max))
                return false;

            // Two lines are on the same sides of each other all along the piece when they are at its two ends
            var start = (Left - slabLeft) / (slabRight - slabLeft);
            var end = (Right - slabLeft) / (slabRight - slabLeft);
            var isAbove = LowLeft > Interpolate(other.HighLeft, other.HighRight, start) && LowRight > Interpolate(other.HighLeft, other.HighRight, end);
            var isBelow = HighLeft < Interpolate(other.LowLeft, other.LowRight, start) && HighRight < Interpolate(other.LowLeft, other.LowRight, end);
            return !isAbove && !isBelow;
        }

        private static double Interpolate(double left, double right, double t) => (left * (1 - t)) + (right * t);
    }
}
