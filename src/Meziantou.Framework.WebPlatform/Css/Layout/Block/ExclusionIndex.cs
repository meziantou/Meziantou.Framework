using System.Runtime.InteropServices;

namespace Meziantou.Framework.WebPlatform.Css.Layout;

/// <summary>
/// An index of the floats of a block formatting context by block offset: the space available next to the floats that intrude into a
/// band is found in a time logarithmic in the number of floats, instead of reading all of them. A box that does not fit next to
/// the floats is moved down below each of them, so reading all the floats at each step would take a time cubic in the size of the
/// document (see <see cref="ExclusionSpace"/>).
/// </summary>
/// <remarks>
/// The edges of the floats split the block axis into pieces, in which the space next to the floats is constant. The space in a
/// band is the smallest one of its pieces: a segment tree gives it. The floats without block size are not in a piece: they are
/// indexed by their position. The floats that need more than their margin box (<see cref="Unindexed"/>) are read one by one.
/// </remarks>
internal sealed class ExclusionIndex
{
    /// <summary>The edges of the floats in the block axis, sorted: the piece <c>i</c> is between the edges <c>i</c> and <c>i + 1</c>.</summary>
    private readonly double[] _edges;

    /// <summary>The segment tree of the pieces: the leaves are in the second half.</summary>
    private readonly ExclusionBand[] _pieces;

    /// <summary>The sorted positions of the floats without block size, and their segment tree.</summary>
    private readonly double[] _pointOffsets;
    private readonly ExclusionBand[] _points;

    /// <summary>Creates the index of floats.</summary>
    /// <param name="exclusions">The floats.</param>
    /// <param name="useFloatAreas">Whether the floats with a float area defined by <c>shape-outside</c> are not indexed (see <see cref="ExclusionSpace.GetOpportunity"/>).</param>
    public ExclusionIndex(ReadOnlySpan<Exclusion> exclusions, bool useFloatAreas)
    {
        var unindexed = new List<Exclusion>();
        var boxes = new List<Exclusion>(exclusions.Length);
        var points = new List<Exclusion>();
        foreach (var exclusion in exclusions)
        {
            var rect = exclusion.MarginBox;
            if ((useFloatAreas && exclusion.Shape is not null) || !double.IsNegativeInfinity(exclusion.VisibleFrom) || !double.IsFinite(rect.BlockStart) || !double.IsFinite(rect.BlockEnd))
            {
                unindexed.Add(exclusion);
            }
            else if (rect.BlockEnd == rect.BlockStart)
            {
                points.Add(exclusion);
            }
            else if (rect.BlockEnd > rect.BlockStart)
            {
                boxes.Add(exclusion);
            }
        }

        Unindexed = [.. unindexed];

        // The pieces: each float is added to the nodes that cover its pieces, then the nodes are pushed down to the leaves
        var edges = new double[boxes.Count * 2];
        for (var i = 0; i < boxes.Count; i++)
        {
            edges[i * 2] = boxes[i].MarginBox.BlockStart;
            edges[(i * 2) + 1] = boxes[i].MarginBox.BlockEnd;
        }

        Array.Sort(edges);
        var edgeCount = 0;
        foreach (var edge in edges)
        {
            if (edgeCount == 0 || edges[edgeCount - 1] != edge)
            {
                edges[edgeCount++] = edge;
            }
        }

        _edges = edges.AsSpan(0, edgeCount).ToArray();
        var pieceCount = Math.Max(0, edgeCount - 1);
        _pieces = CreateTree(pieceCount);
        foreach (var box in boxes)
        {
            var band = ExclusionBand.Create(box);
            var start = Array.BinarySearch(_edges, box.MarginBox.BlockStart) + pieceCount;
            var end = Array.BinarySearch(_edges, box.MarginBox.BlockEnd) + pieceCount;
            for (; start < end; start >>= 1, end >>= 1)
            {
                if ((start & 1) != 0)
                {
                    _pieces[start] = _pieces[start].Intersect(band);
                    start++;
                }

                if ((end & 1) != 0)
                {
                    end--;
                    _pieces[end] = _pieces[end].Intersect(band);
                }
            }
        }

        for (var i = 1; i < pieceCount; i++)
        {
            _pieces[i * 2] = _pieces[i * 2].Intersect(_pieces[i]);
            _pieces[(i * 2) + 1] = _pieces[(i * 2) + 1].Intersect(_pieces[i]);
        }

        ComputeNodes(_pieces);

        // The floats without block size
        points.Sort((x, y) => x.MarginBox.BlockStart.CompareTo(y.MarginBox.BlockStart));
        _pointOffsets = new double[points.Count];
        _points = CreateTree(points.Count);
        for (var i = 0; i < points.Count; i++)
        {
            _pointOffsets[i] = points[i].MarginBox.BlockStart;
            _points[points.Count + i] = ExclusionBand.Create(points[i]);
        }

        ComputeNodes(_points);
    }

    /// <summary>The floats that are not in the index: the ones with a float area, and the ones pushed to a fragmentainer (<see cref="Exclusion.VisibleFrom"/>).</summary>
    public Exclusion[] Unindexed { get; }

    /// <summary>Returns the space next to the indexed floats that intrude into a band (see <see cref="ExclusionSpace.Intrudes"/>).</summary>
    public ExclusionBand GetBand(double blockStart, double blockEnd)
    {
        var result = ExclusionBand.Empty;
        var pieceCount = _edges.Length - 1;
        if (pieceCount > 0)
        {
            // From the piece that contains the start of the band, or that is after it, to the last one that starts before its end
            var start = Math.Max(0, GetFirstAfter(_edges, blockStart) - 1);
            var end = Math.Min(pieceCount, blockEnd > blockStart ? GetFirstAtOrAfter(_edges, blockEnd) : GetFirstAfter(_edges, blockStart));
            result = Query(_pieces, start, end, result);
        }

        if (_pointOffsets.Length > 0)
        {
            result = Query(_points, GetFirstAfter(_pointOffsets, blockStart), GetFirstAtOrAfter(_pointOffsets, blockEnd), result);
        }

        return result;
    }

    /// <summary>Returns the first position after a block offset where an indexed float starts or ends, or +∞.</summary>
    public double GetNextEdge(double blockOffset)
    {
        var edge = GetFirstAfter(_edges, blockOffset);
        var point = GetFirstAfter(_pointOffsets, blockOffset);
        return Math.Min(edge < _edges.Length ? _edges[edge] : double.PositiveInfinity, point < _pointOffsets.Length ? _pointOffsets[point] : double.PositiveInfinity);
    }

    private static ExclusionBand[] CreateTree(int count)
    {
        var tree = new ExclusionBand[count * 2];
        Array.Fill(tree, ExclusionBand.Empty);
        return tree;
    }

    private static void ComputeNodes(ExclusionBand[] tree)
    {
        for (var i = (tree.Length / 2) - 1; i > 0; i--)
        {
            tree[i] = tree[i * 2].Intersect(tree[(i * 2) + 1]);
        }
    }

    private static ExclusionBand Query(ExclusionBand[] tree, int start, int end, ExclusionBand result)
    {
        var count = tree.Length / 2;
        for (start += count, end += count; start < end; start >>= 1, end >>= 1)
        {
            if ((start & 1) != 0)
            {
                result = result.Intersect(tree[start++]);
            }

            if ((end & 1) != 0)
            {
                result = result.Intersect(tree[--end]);
            }
        }

        return result;
    }

    /// <summary>Returns the index of the first value greater than <paramref name="value"/>.</summary>
    private static int GetFirstAfter(double[] values, double value)
    {
        var low = 0;
        var high = values.Length;
        while (low < high)
        {
            var middle = (low + high) >>> 1;
            if (values[middle] > value)
            {
                high = middle;
            }
            else
            {
                low = middle + 1;
            }
        }

        return low;
    }

    /// <summary>Returns the index of the first value greater than or equal to <paramref name="value"/>.</summary>
    private static int GetFirstAtOrAfter(double[] values, double value)
    {
        var low = 0;
        var high = values.Length;
        while (low < high)
        {
            var middle = (low + high) >>> 1;
            if (values[middle] >= value)
            {
                high = middle;
            }
            else
            {
                low = middle + 1;
            }
        }

        return low;
    }
}

/// <summary>The space next to the floats that intrude into a band of a block formatting context (see <see cref="ExclusionIndex"/>).</summary>
/// <param name="LineLeft">The largest line-right edge of the line-left floats, or -∞.</param>
/// <param name="LineRight">The smallest line-left edge of the line-right floats, or +∞.</param>
/// <param name="BlockEnd">The first block-end edge of the floats, or +∞ when no float intrudes into the band.</param>
/// <param name="FloatLineLeft">As <paramref name="LineLeft"/>, for the floats that have an inline size (see <see cref="ExclusionSpace.GetFloatEdges"/>).</param>
/// <param name="FloatLineRight">As <paramref name="LineRight"/>, for the floats that have an inline size.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct ExclusionBand(double LineLeft, double LineRight, double BlockEnd, double FloatLineLeft, double FloatLineRight)
{
    public static ExclusionBand Empty { get; } = new(double.NegativeInfinity, double.PositiveInfinity, double.PositiveInfinity, double.NegativeInfinity, double.PositiveInfinity);

    public static ExclusionBand Create(in Exclusion exclusion)
    {
        var rect = exclusion.MarginBox;
        var hasInlineSize = rect.InlineEnd > rect.InlineStart;
        return exclusion.Side == FloatSide.LineLeft
            ? Empty with { LineLeft = rect.InlineEnd, BlockEnd = rect.BlockEnd, FloatLineLeft = hasInlineSize ? rect.InlineEnd : double.NegativeInfinity }
            : Empty with { LineRight = rect.InlineStart, BlockEnd = rect.BlockEnd, FloatLineRight = hasInlineSize ? rect.InlineStart : double.PositiveInfinity };
    }

    /// <summary>Returns the space next to the floats of two bands.</summary>
    public ExclusionBand Intersect(in ExclusionBand other) => new(
        Math.Max(LineLeft, other.LineLeft),
        Math.Min(LineRight, other.LineRight),
        Math.Min(BlockEnd, other.BlockEnd),
        Math.Max(FloatLineLeft, other.FloatLineLeft),
        Math.Min(FloatLineRight, other.FloatLineRight));
}
