using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Geo.Internals;

/// <summary>Computes the outline of the area a set of rings fills, or of a combination of the areas two sets of rings fill.</summary>
/// <remarks>
/// <para>
/// This is the method of the combiner of <c>Meziantou.Framework.Imaging</c>, on rings of positions instead of paths. The
/// longitudes and latitudes are moved to the nearest point of a grid of 1/10,000,000 of a degree (about a centimeter). The
/// result is the boundary of the area that is kept: closed contours of straight segments whose vertices are on that grid,
/// which share no more than vertices. The area is on the left of each contour: its exterior contours turn counter-clockwise
/// and its holes clockwise, as GeoJSON wants them.
/// </para>
/// <para>
/// Everything is computed on the integers of the grid, exactly, so that no decision depends on a rounding: the segments
/// are cut where they meet (and snapped to the points where they meet when cutting does not converge), the segments that
/// have the same ends become one edge, a sweep gives the winding numbers on both sides of every edge, and the edges that
/// separate an area that is kept from one that is not are followed from edge to edge.
/// </para>
/// </remarks>
internal static class PolygonCombiner
{
    /// <summary>The number of units of the grid in a degree.</summary>
    public const double GridScale = 10_000_000;

    /// <summary>The largest coordinate, in degrees, that the grid supports without overflowing the exact computations.</summary>
    public const double MaxCoordinate = 100_000;

    /// <summary>The number of times the segments are cut before they are snapped.</summary>
    private const int DefaultMaxPasses = 8;

    /// <summary>The number of comparisons of the bounds of a pair, for each segment, before the segments that are left are searched with <see cref="SegmentPairFinder{TVisitor}"/>, which costs more for each segment but not for each pair.</summary>
    private const int MaxComparisonsPerSegment = 2048;

    /// <summary>The cost of the visit of a pair of segments, compared to the one of the comparison of their bounds.</summary>
    private const int ComparisonsPerVisit = 16;

    /// <summary>The distance under which two segments may have to be cut, in units of the grid: more than the ones of <see cref="AddCutWhenNear"/>.</summary>
    private const int PairReach = 2;

    /// <summary>Computes the outline of what a set of rings fills, or of what two sets of rings fill, combined.</summary>
    /// <param name="first">The rings of the first area.</param>
    /// <param name="second">The rings of the second area, or <see langword="null"/> for the outline of the first one alone.</param>
    /// <param name="mode">What is kept of the two areas.</param>
    /// <param name="firstFillRule">How the rings of the first area fill the plane.</param>
    /// <param name="secondFillRule">How the rings of the second area fill the plane.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The contours, on the grid, without repeating their first vertex.</returns>
    /// <exception cref="InvalidOperationException">The segments still meet elsewhere than at their ends once they are snapped.</exception>
    public static List<(long X, long Y)[]> Combine(IEnumerable<IReadOnlyList<GeoPosition>> first, IEnumerable<IReadOnlyList<GeoPosition>>? second, PolygonCombineMode mode, PolygonFillRule firstFillRule, PolygonFillRule secondFillRule, CancellationToken cancellationToken) =>
        Combine(first, second, mode, firstFillRule, secondFillRule, MaxComparisonsPerSegment, cancellationToken);

    /// <summary>Computes the outline with another number of comparisons for each segment before the others are searched in slabs: 0 to always search them in slabs. The outline is the same.</summary>
    internal static List<(long X, long Y)[]> Combine(IEnumerable<IReadOnlyList<GeoPosition>> first, IEnumerable<IReadOnlyList<GeoPosition>>? second, PolygonCombineMode mode, PolygonFillRule firstFillRule, PolygonFillRule secondFillRule, int maxComparisonsPerSegment, CancellationToken cancellationToken)
    {
        var segments = new List<Segment>();
        foreach (var ring in first)
        {
            AddRing(segments, ring, source: 0);
        }

        if (second is not null)
        {
            foreach (var ring in second)
            {
                AddRing(segments, ring, source: 1);
            }
        }

        var contours = new List<(long X, long Y)[]>();
        if (segments.Count != 0)
        {
            segments = Planarize(segments, DefaultMaxPasses, maxComparisonsPerSegment, cancellationToken);
            var edges = BuildEdges(segments);
            ComputeWindings(edges, cancellationToken);
            Trace(edges, mode, firstFillRule, secondFillRule, contours, cancellationToken);
        }

        return contours;
    }

    /// <summary>Gets the position of a point of the grid.</summary>
    public static GeoPosition ToPosition((long X, long Y) point) => new(point.X / GridScale, point.Y / GridScale);

    /// <summary>Moves a coordinate to the grid: the nearest unit, halves upward.</summary>
    public static long ToGrid(double value) => (long)Math.Floor((value * GridScale) + 0.5);

    /// <summary>Cuts the segments until two of them only meet at their ends.</summary>
    /// <exception cref="InvalidOperationException">The segments still meet elsewhere than at their ends once they are snapped.</exception>
    private static List<Segment> Planarize(List<Segment> segments, int maxPasses, int maxComparisonsPerSegment, CancellationToken cancellationToken)
    {
        var cuts = new List<Cut>();

        // The segments that have the same ends are cut at the same points. They are merged into one, which counts them,
        // before each pass: paths that go over the same line many times would otherwise be cut at each other that many
        // times. The limits below are on the numbers of segments and cuts there would be without merging them.

        // The first pass cuts the segments where the paths cross, which can make many more of them. A cut moves a
        // segment by about a unit of the grid, which can make it meet the segments around it: the passes that follow
        // cut those. Paths that are not built against the method are done in a few of them, each one making fewer cuts
        // than the one before. Segments that are almost on the same line are not: each cut turns a piece across its
        // neighbors, the cuts make new meetings faster than they remove them, and the segments are snapped instead.
        var limit = long.MaxValue;
        var previous = long.MaxValue;
        long segmentCount = segments.Count;
        for (var pass = 0; ; pass++)
        {
            var isComplete = FindCuts(segments, cuts, previous, out var cutCount, maxComparisonsPerSegment, cancellationToken);
            if (cuts.Count == 0)
                return segments;

            if (!isComplete || pass == maxPasses || segmentCount > limit)
                break;

            previous = cutCount;
            segments = Split(segments, cuts, out segmentCount);
            if (pass == 0)
            {
                limit = (segmentCount * 16) + 4096;
            }
        }

        segments.RemoveAll(segment => segment.Count == 0);
        segments = Snap(segments, maxComparisonsPerSegment, cancellationToken);

        // The edges are swept on the assumption that they only meet at their ends: a wrong outline is never returned.
        // The segments of a bundle are snapped to the same points: each one is only checked once.
        var distinct = new HashSet<Segment>(segments.Count);
        foreach (ref readonly var segment in CollectionsMarshal.AsSpan(segments))
        {
            var isForward = segment.X0 != segment.X1 ? segment.X0 < segment.X1 : segment.Y0 < segment.Y1;
            distinct.Add(isForward ? segment with { First = 1, Second = 0 } : new Segment(segment.X1, segment.Y1, segment.X0, segment.Y0, First: 1, Second: 0));
        }

        var unique = new Segment[distinct.Count];
        distinct.CopyTo(unique);
        var check = new PlanarityCheck();
        Sweep(unique, GetSweepOrder(unique), reach: 0, ref check, maxComparisonsPerSegment, cancellationToken);
        if (check.IsViolated)
            throw new InvalidOperationException("The outline cannot be computed: the segments of the paths could not be cut so that they only meet at their ends.");

        return segments;
    }

    /// <summary>Finds where the segments meet elsewhere than at their ends, sorted by segment and by position along it.</summary>
    /// <param name="segments">The segments. Those that have the same ends are merged, which leaves the others with a count of zero.</param>
    /// <param name="cuts">The cuts, once for each pair of merged segments.</param>
    /// <param name="maxCuts">The number of cuts to stop at, counted for each pair of segments before they are merged.</param>
    /// <param name="cutCount">The number of cuts, counted for each pair of segments before they are merged.</param>
    /// <param name="maxComparisonsPerSegment">The number of comparisons, for each segment, before the others are searched in slabs.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns><see langword="false"/> when the search stopped at the largest number of cuts, which leaves them unsorted.</returns>
    private static bool FindCuts(List<Segment> segments, List<Cut> cuts, long maxCuts, out long cutCount, int maxComparisonsPerSegment, CancellationToken cancellationToken)
    {
        cuts.Clear();
        var span = CollectionsMarshal.AsSpan(segments);
        var order = Merge(span, GetSweepOrder(span));

        // What is within reach of a segment: two units of the grid around it
        var collector = new CutCollector(cuts, maxCuts);
        var isComplete = Sweep(span, order, reach: PairReach, ref collector, maxComparisonsPerSegment, cancellationToken);
        cutCount = collector.Count;
        if (!isComplete)
            return false;

        // Two cuts that compare equal are the same: the order is the same whatever the sort, which compares without a delegate call
        cuts.Sort();
        return true;
    }

    /// <summary>Gets the segments in the order of the sweep.</summary>
    private static SweepKey[] GetSweepOrder(ReadOnlySpan<Segment> span)
    {
        // The segments from the left: one only meets those that start before it ends. The keys are sorted by their
        // comparison, without a delegate call for each one; the index breaks the ties, so the order is always the same.
        var order = new SweepKey[span.Length];
        for (var i = 0; i < order.Length; i++)
        {
            ref readonly var segment = ref span[i];
            order[i] = new SweepKey(Math.Min(segment.X0, segment.X1), Math.Min(segment.Y0, segment.Y1), i);
        }

        Array.Sort(order);
        return order;
    }

    /// <summary>Merges each segment into the first one that has the same ends and the same direction, and removes it from the order of the sweep.</summary>
    /// <remarks>
    /// Segments of opposite directions are not merged: two cuts at the same position along them are not in the opposite
    /// order on the second one. Those that cancel each other are kept too, as they cut the segments they meet.
    /// </remarks>
    private static ReadOnlySpan<SweepKey> Merge(Span<Segment> segments, SweepKey[] order)
    {
        const int MinCountToHash = 32;

        // Such segments have the same start and low coordinates
        var kept = 0;
        var firstKept = 0;

        // The segments of the same start and low coordinates by their ends, once there are many of them
        Dictionary<(long X0, long Y0, long X1, long Y1), int>? indexes = null;
        for (var i = 0; i < order.Length; i++)
        {
            var key = order[i];
            if (kept == 0 || key.Start != order[firstKept].Start || key.Low != order[firstKept].Low)
            {
                firstKept = kept;
                indexes = null;
            }

            ref var segment = ref segments[key.Index];
            var k = firstKept;
            if (kept - firstKept < MinCountToHash)
            {
                while (k < kept && !segment.HasSameEnds(segments[order[k].Index]))
                {
                    k++;
                }
            }
            else
            {
                if (indexes is null)
                {
                    indexes = [];
                    for (; k < kept; k++)
                    {
                        indexes.Add(segments[order[k].Index].Ends, k);
                    }
                }

                k = indexes.GetValueOrDefault(segment.Ends, kept);
            }

            if (k == kept)
            {
                order[kept] = key;
                indexes?.Add(segment.Ends, kept);
                kept++;
            }
            else
            {
                ref var merged = ref segments[order[k].Index];
                merged = merged with { First = merged.First + segment.First, Second = merged.Second + segment.Second };
                segment = segment with { First = 0, Second = 0 };
            }
        }

        return order.AsSpan(0, kept);
    }

    /// <summary>
    /// Gives a visitor the pairs of segments whose bounds, enlarged by a number of units of the grid, overlap, until it asks
    /// to stop. The pairs whose bounds overlap but that are far from each other can be left out.
    /// </summary>
    /// <returns><see langword="false"/> when the visitor asked to stop.</returns>
    private static bool Sweep<TVisitor>(ReadOnlySpan<Segment> span, ReadOnlySpan<SweepKey> order, long reach, ref TVisitor visitor, int maxComparisonsPerSegment, CancellationToken cancellationToken)
        where TVisitor : struct, IPairVisitor
    {
        // Most of the time, a segment is only compared to a few others: a tree would cost more
        var comparisons = 0L;
        var maxComparisons = (long)maxComparisonsPerSegment * order.Length;
        for (var i = 0; i < order.Length; i++)
        {
            if ((i & 63) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (comparisons > maxComparisons)
                return SweepSlabs(span, order[i..], ref visitor, cancellationToken);

            var first = order[i].Index;
            ref readonly var s = ref span[first];
            var right = Math.Max(s.X0, s.X1) + reach;
            var top = Math.Min(s.Y0, s.Y1) - reach;
            var bottom = Math.Max(s.Y0, s.Y1) + reach;
            var j = i + 1;
            for (; j < order.Length && order[j].Start <= right; j++)
            {
                var second = order[j].Index;
                ref readonly var t = ref span[second];
                if (Math.Min(t.Y0, t.Y1) > bottom || Math.Max(t.Y0, t.Y1) < top)
                    continue;

                comparisons += ComparisonsPerVisit;
                if (!visitor.Visit(first, s, second, t, long.MinValue, long.MaxValue))
                    return false;
            }

            comparisons += j - i;
        }

        return true;
    }

    /// <summary>Gives a visitor the pairs of segments that are near each other, between some abscissas, until it asks to stop.</summary>
    /// <returns><see langword="false"/> when the visitor asked to stop.</returns>
    private static bool SweepSlabs<TVisitor>(ReadOnlySpan<Segment> span, ReadOnlySpan<SweepKey> order, ref TVisitor visitor, CancellationToken cancellationToken)
        where TVisitor : struct, IPairVisitor
    {
        var segments = new Segment[order.Length];
        var indexes = new int[order.Length];
        var items = new SegmentPairFinder<SlabVisitor<TVisitor>>.Item[order.Length];
        for (var i = 0; i < order.Length; i++)
        {
            indexes[i] = order[i].Index;
            segments[i] = span[order[i].Index];
            items[i] = new(segments[i].X0, segments[i].Y0, segments[i].X1, segments[i].Y1);
        }

        var finder = new SegmentPairFinder<SlabVisitor<TVisitor>>(items, PairReach, new SlabVisitor<TVisitor>(segments, indexes, visitor), cancellationToken);
        var isComplete = finder.Run();
        visitor = finder.Visitor.Visitor;
        return isComplete;
    }

    /// <summary>
    /// Snaps the segments to the hot points of the grid, their ends and the points nearest to their crossings: each
    /// segment becomes the segments between the hot points whose square it goes through, in their order along it.
    /// </summary>
    /// <remarks>
    /// The square of a point of the grid is the points that are moved to it: from half a unit before it, included, to
    /// half a unit after it, excluded, on both axes. The squares do not overlap, and a segment that goes through the
    /// squares of two hot points also goes through the square of every hot point between them: the segments that are
    /// made meet at their ends or are the same, and no end is on another one.
    /// </remarks>
    private static List<Segment> Snap(List<Segment> segments, int maxComparisonsPerSegment, CancellationToken cancellationToken)
    {
        var span = CollectionsMarshal.AsSpan(segments);
        var hot = new HashSet<(long X, long Y)>();
        foreach (ref readonly var segment in span)
        {
            hot.Add((segment.X0, segment.Y0));
            hot.Add((segment.X1, segment.Y1));
        }

        var collector = new CrossingCollector(hot);
        Sweep(span, GetSweepOrder(span), reach: 0, ref collector, maxComparisonsPerSegment, cancellationToken);
        var points = new (long X, long Y)[hot.Count];
        hot.CopyTo(points);
        Array.Sort(points);

        var result = new List<Segment>(span.Length + points.Length);
        var found = new List<(Entry Entry, long X, long Y)>();
        for (var i = 0; i < span.Length; i++)
        {
            if ((i & 63) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            // A square meets the segment only when its point is within the bounds of the segment, whose ends are on the grid
            ref readonly var s = ref span[i];
            var left = Math.Min(s.X0, s.X1);
            var right = Math.Max(s.X0, s.X1);
            var top = Math.Min(s.Y0, s.Y1);
            var bottom = Math.Max(s.Y0, s.Y1);
            found.Clear();
            for (var index = LowerBound(points, left); index < points.Length && points[index].X <= right; index++)
            {
                var (x, y) = points[index];
                if (y >= top && y <= bottom && TryEnter(s, x, y, out var entry))
                {
                    found.Add((entry, x, y));
                }
            }

            // The ends of the segment are hot: the first point is its start and the last one its end
            found.Sort((a, b) => a.Entry.CompareOrder(b.Entry));
            for (var k = 1; k < found.Count; k++)
            {
                result.Add(new Segment(found[k - 1].X, found[k - 1].Y, found[k].X, found[k].Y, s.First, s.Second));
            }
        }

        return result;

        static int LowerBound((long X, long Y)[] points, long x)
        {
            var low = 0;
            var high = points.Length;
            while (low < high)
            {
                var middle = (low + high) >>> 1;
                if (points[middle].X < x)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle;
                }
            }

            return low;
        }
    }

    /// <summary>Gets where a segment enters the square of a point of the grid, as a position from 0 at its start to 1 at its end.</summary>
    private static bool TryEnter(in Segment segment, long x, long y, out Entry entry)
    {
        entry = default;
        long dx = segment.X1 - segment.X0;
        long dy = segment.Y1 - segment.Y0;

        // The square is further than half a diagonal from the line when the distance from the line to its point,
        // the cross product over the length, exceeds it: 2 cross^2 > length^2. Over the sum of the two differences,
        // which the length is not above, it is further than a unit, which also keeps the square within 128 bits.
        var cross = Int128.Abs(Side(segment, x, y));
        if (cross > Math.Abs(dx) + Math.Abs(dy) || 2 * cross * cross > ((Int128)dx * dx) + ((Int128)dy * dy))
            return false;

        // The positions where the segment is within the square, on each axis, in halves of a unit
        var low = new Entry(0, 1, IsOpen: false);
        var high = new Entry(1, 1, IsOpen: false);
        if (!Clip(2 * segment.X0, 2 * dx, (2 * x) - 1, (2 * x) + 1, ref low, ref high) || !Clip(2 * segment.Y0, 2 * dy, (2 * y) - 1, (2 * y) + 1, ref low, ref high))
            return false;

        var order = low.CompareValue(high);
        if (order > 0 || (order == 0 && (low.IsOpen || high.IsOpen)))
            return false;

        entry = low;
        return true;

        // Keeps the positions where start + position * step is at least min, and below max
        static bool Clip(long start, long step, long min, long max, ref Entry low, ref Entry high)
        {
            if (step == 0)
                return min <= start && start < max;

            if (step > 0)
            {
                Raise(ref low, new Entry(min - start, step, IsOpen: false));
                Lower(ref high, new Entry(max - start, step, IsOpen: true));
            }
            else
            {
                Lower(ref high, new Entry(start - min, -step, IsOpen: false));
                Raise(ref low, new Entry(start - max, -step, IsOpen: true));
            }

            return true;
        }

        static void Raise(ref Entry low, Entry bound)
        {
            var order = bound.CompareValue(low);
            if (order > 0 || (order == 0 && bound.IsOpen))
            {
                low = bound;
            }
        }

        static void Lower(ref Entry high, Entry bound)
        {
            var order = bound.CompareValue(high);
            if (order < 0 || (order == 0 && bound.IsOpen))
            {
                high = bound;
            }
        }
    }

    /// <summary>Gets the point of the grid nearest to where two segments cross, when each one has an end on each side of the other.</summary>
    private static bool TryGetCrossing(in Segment first, in Segment second, out long x, out long y)
    {
        // The side of each end of a segment, from the line of the other one
        var a = Side(second, first.X0, first.Y0);
        var b = Side(second, first.X1, first.Y1);
        var c = Side(first, second.X0, second.Y0);
        var d = Side(first, second.X1, second.Y1);
        if (((a > 0 && b < 0) || (a < 0 && b > 0)) && ((c > 0 && d < 0) || (c < 0 && d > 0)))
        {
            var divisor = a - b;
            x = first.X0 + RoundedDivide((first.X1 - first.X0) * a, divisor);
            y = first.Y0 + RoundedDivide((first.Y1 - first.Y0) * a, divisor);
            return true;
        }

        x = 0;
        y = 0;
        return false;
    }

    /// <summary>Gets a value indicating whether a point is on a segment, elsewhere than at its ends.</summary>
    private static bool IsInside(in Segment segment, long x, long y)
    {
        if (Side(segment, x, y) != 0 || (x == segment.X0 && y == segment.Y0) || (x == segment.X1 && y == segment.Y1))
            return false;

        var along = ((Int128)(x - segment.X0) * (segment.X1 - segment.X0)) + ((Int128)(y - segment.Y0) * (segment.Y1 - segment.Y0));
        var lengthSquared = ((Int128)(segment.X1 - segment.X0) * (segment.X1 - segment.X0)) + ((Int128)(segment.Y1 - segment.Y0) * (segment.Y1 - segment.Y0));
        return along > 0 && along < lengthSquared;
    }

    /// <summary>Makes each segment the segments between its cuts, in their order along it.</summary>
    /// <param name="segments">The segments, merged.</param>
    /// <param name="cuts">The cuts, sorted.</param>
    /// <param name="segmentCount">The number of segments there are, counting each one that is merged.</param>
    private static List<Segment> Split(List<Segment> segments, List<Cut> cuts, out long segmentCount)
    {
        segmentCount = 0;
        var span = CollectionsMarshal.AsSpan(segments);
        var result = new List<Segment>(segments.Count + cuts.Count);
        var next = 0;
        for (var i = 0; i < span.Length; i++)
        {
            ref readonly var s = ref span[i];
            if (s.Count == 0)
                continue;

            var x = s.X0;
            var y = s.Y0;
            for (; next < cuts.Count && cuts[next].Segment == i; next++)
            {
                var cut = cuts[next];
                if (cut.X == x && cut.Y == y)
                    continue;

                result.Add(new Segment(x, y, cut.X, cut.Y, s.First, s.Second));
                segmentCount += s.Count;
                x = cut.X;
                y = cut.Y;
            }

            if (x != s.X1 || y != s.Y1)
            {
                result.Add(new Segment(x, y, s.X1, s.Y1, s.First, s.Second));
                segmentCount += s.Count;
            }
        }

        return result;
    }

    /// <summary>Records where two segments are cut by each other: at an end of one that is on the other, or else where they cross.</summary>
    private static void AddCuts(int firstIndex, in Segment first, int secondIndex, in Segment second, List<Cut> cuts)
    {
        // An end that is on the other segment, or was before the grid moved them apart, cuts it: no vertex is added
        var count = cuts.Count;
        AddCutWhenNear(secondIndex, second, first.X0, first.Y0, cuts);
        AddCutWhenNear(secondIndex, second, first.X1, first.Y1, cuts);
        AddCutWhenNear(firstIndex, first, second.X0, second.Y0, cuts);
        AddCutWhenNear(firstIndex, first, second.X1, second.Y1, cuts);
        if (cuts.Count != count)
            return;

        // They cross at a point of both, which is cut at the nearest point of the grid
        if (TryGetCrossing(first, second, out var x, out var y))
        {
            AddCut(firstIndex, first, x, y, cuts);
            AddCut(secondIndex, second, x, y, cuts);
        }
    }

    /// <summary>
    /// Cuts a segment at a point that is on it, or within a unit and a half of the grid of it: two points that were on
    /// each other before they were moved to the grid are no further apart than the square root of two.
    /// </summary>
    private static void AddCutWhenNear(int index, in Segment segment, long x, long y, List<Cut> cuts)
    {
        if ((x == segment.X0 && y == segment.Y0) || (x == segment.X1 && y == segment.Y1))
            return;

        Int128 dx = segment.X1 - segment.X0;
        Int128 dy = segment.Y1 - segment.Y0;
        Int128 px = x - segment.X0;
        Int128 py = y - segment.Y0;
        var along = (px * dx) + (py * dy);
        var lengthSquared = (dx * dx) + (dy * dy);
        if (along < 0 || along > lengthSquared)
            return;

        // The distance to the line is the cross product over the length: at most 3/2 when 4 cross^2 <= 9 length^2.
        // The length is at most the sum of the two differences, which keeps the square within 128 bits.
        var cross = Int128.Abs((dx * py) - (dy * px));
        if (cross > 2 * (Int128.Abs(dx) + Int128.Abs(dy)) || 4 * cross * cross > 9 * lengthSquared)
            return;

        // Both parts must be shorter than the segment: three vertices closer to each other than the tolerance would
        // otherwise cut the segments between them at each other without end
        Int128 qx = x - segment.X1;
        Int128 qy = y - segment.Y1;
        if ((px * px) + (py * py) >= lengthSquared || (qx * qx) + (qy * qy) >= lengthSquared)
            return;

        cuts.Add(new Cut(index, along, x, y));
    }

    private static void AddCut(int index, in Segment segment, long x, long y, List<Cut> cuts)
    {
        if ((x == segment.X0 && y == segment.Y0) || (x == segment.X1 && y == segment.Y1))
            return;

        var position = ((Int128)(x - segment.X0) * (segment.X1 - segment.X0)) + ((Int128)(y - segment.Y0) * (segment.Y1 - segment.Y0));
        cuts.Add(new Cut(index, position, x, y));
    }

    /// <summary>Gets a number whose sign tells the side of the line of a segment a point is on; zero on the line.</summary>
    private static Int128 Side(in Segment segment, long x, long y)
        => ((Int128)(segment.X1 - segment.X0) * (y - segment.Y0)) - ((Int128)(segment.Y1 - segment.Y0) * (x - segment.X0));

    /// <summary>Divides and rounds to the nearest integer, a half toward positive infinity.</summary>
    private static long RoundedDivide(Int128 numerator, Int128 divisor)
    {
        if (divisor < 0)
        {
            numerator = -numerator;
            divisor = -divisor;
        }

        var doubled = (numerator * 2) + divisor;
        var quotient = doubled / (divisor * 2);
        if (doubled < 0 && quotient * divisor * 2 != doubled)
        {
            quotient--;
        }

        return (long)quotient;
    }

    /// <summary>Merges the segments that have the same ends into edges, from the top-left one.</summary>
    private static Edge[] BuildEdges(List<Segment> segments)
    {
        var counts = new Dictionary<(long LowX, long LowY, long HighX, long HighY), (int First, int Second)>(segments.Count);
        foreach (ref readonly var segment in CollectionsMarshal.AsSpan(segments))
        {
            // An edge goes from its top end to its bottom end, or from its left end to its right end when it is horizontal
            var isForward = segment.Y0 != segment.Y1 ? segment.Y0 < segment.Y1 : segment.X0 < segment.X1;
            var key = isForward ? (segment.X0, segment.Y0, segment.X1, segment.Y1) : (segment.X1, segment.Y1, segment.X0, segment.Y0);
            ref var count = ref CollectionsMarshal.GetValueRefOrAddDefault(counts, key, out _);
            var step = isForward ? 1 : -1;
            count.First += step * segment.First;
            count.Second += step * segment.Second;
        }

        var edges = new List<Edge>(counts.Count);
        foreach (var (key, count) in counts)
        {
            // As many segments each way: the edge separates nothing
            if (count.First != 0 || count.Second != 0)
            {
                edges.Add(new Edge { LowX = key.LowX, LowY = key.LowY, HighX = key.HighX, HighY = key.HighY, First = count.First, Second = count.Second });
            }
        }

        var result = edges.ToArray();

        // The keys of the edges are distinct: the order is the same whatever the sort, which compares without a delegate call
        Array.Sort(result);
        return result;
    }

    /// <summary>
    /// Gives each edge the winding numbers of the points on its left (of the points under it, for a horizontal edge):
    /// those of the points on its other side are these numbers plus the counts of the edge.
    /// </summary>
    private static void ComputeWindings(Edge[] edges, CancellationToken cancellationToken)
    {
        // The edges are in the order of the rows they start on
        var ends = new long[edges.Length];
        var ending = new int[edges.Length];
        for (var i = 0; i < edges.Length; i++)
        {
            ends[i] = edges[i].HighY;
            ending[i] = i;
        }

        Array.Sort(ends, ending);
        var active = new ActiveEdgeTree(edges.Length);
        var next = 0;
        var nextEnd = 0;
        for (var row = 0; nextEnd < ends.Length; row++)
        {
            if ((row & 63) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var y = next < edges.Length ? Math.Min(edges[next].LowY, ends[nextEnd]) : ends[nextEnd];

            // The edges that end on this row leave; those that start on it come in, at their place from the left
            for (; nextEnd < ends.Length && ends[nextEnd] == y; nextEnd++)
            {
                if (!edges[ending[nextEnd]].IsHorizontal)
                {
                    active.Remove(ending[nextEnd]);
                }
            }

            var start = next;
            while (next < edges.Length && edges[next].LowY == y)
            {
                next++;
            }

            if (next == start)
                continue;

            for (var i = start; i < next; i++)
            {
                if (!edges[i].IsHorizontal)
                {
                    // Twice the row in the middle of this row and of the next one, where no two edges are at the same place
                    var following = next < edges.Length ? Math.Min(edges[next].LowY, ends[nextEnd]) : ends[nextEnd];
                    AddActive(active, edges, i, y + following);
                }
            }

            // The edges only meet at their ends: the points on the left of an edge are in the same area all along it, so
            // its winding numbers are those of the row it starts on. Only the edges that start on this row get theirs.
            for (var i = start; i < next; i++)
            {
                if (!edges[i].IsHorizontal)
                {
                    (edges[i].WindingFirst, edges[i].WindingSecond) = active.GetSumsBefore(i);
                }
            }

            // Under a horizontal edge: on the right of the last edge that goes down from its left end, or from further left
            for (var i = start; i < next; i++)
            {
                ref var edge = ref edges[i];
                if (!edge.IsHorizontal)
                    continue;

                var last = -1;
                for (var other = active.Root; other >= 0;)
                {
                    if (IsAtOrBefore(edges[other], y, edge.LowX))
                    {
                        last = other;
                        other = active.GetRight(other);
                    }
                    else
                    {
                        other = active.GetLeft(other);
                    }
                }

                edge.WindingFirst = last < 0 ? 0 : edges[last].WindingFirst + edges[last].First;
                edge.WindingSecond = last < 0 ? 0 : edges[last].WindingSecond + edges[last].Second;
            }
        }
    }

    /// <summary>Adds an edge to the ones that are crossed, at its place from the left on a row, given as twice its coordinate.</summary>
    private static void AddActive(ActiveEdgeTree active, Edge[] edges, int index, long doubledY)
    {
        var parent = -1;
        var isLeft = false;
        for (var other = active.Root; other >= 0; other = isLeft ? active.GetLeft(other) : active.GetRight(other))
        {
            parent = other;
            isLeft = ComparePositions(edges[other], edges[index], doubledY) >= 0;
        }

        active.Add(index, parent, isLeft, edges[index].First, edges[index].Second);
    }

    /// <summary>Compares the horizontal positions of two edges that are not horizontal on a row both cross, given as twice its coordinate.</summary>
    private static int ComparePositions(in Edge a, in Edge b, long doubledY)
    {
        // The position of an edge is its numerator over twice its height
        var heightA = (Int128)(a.HighY - a.LowY) * 2;
        var heightB = (Int128)(b.HighY - b.LowY) * 2;
        var numeratorA = (a.LowX * heightA) + ((Int128)(a.HighX - a.LowX) * (doubledY - (2 * a.LowY)));
        var numeratorB = (b.LowX * heightB) + ((Int128)(b.HighX - b.LowX) * (doubledY - (2 * b.LowY)));
        return (numeratorA * heightB).CompareTo(numeratorB * heightA);
    }

    /// <summary>Gets a value indicating whether an edge that is not horizontal is, on a row it reaches, at a position or on its left.</summary>
    private static bool IsAtOrBefore(in Edge edge, long y, long x)
    {
        var height = (Int128)(edge.HighY - edge.LowY);
        return (edge.LowX * height) + ((Int128)(edge.HighX - edge.LowX) * (y - edge.LowY)) <= x * height;
    }

    /// <summary>Follows the edges of the boundary of the area that is kept, and adds each contour to a path.</summary>
    private static void Trace(Edge[] edges, PolygonCombineMode mode, PolygonFillRule firstFillRule, PolygonFillRule secondFillRule, List<(long X, long Y)[]> contours, CancellationToken cancellationToken)
    {
        // The edges of the boundary, directed so that the area is on their right when the y axis goes down: on their left on a map
        var boundary = new List<Directed>();
        foreach (ref readonly var edge in edges.AsSpan())
        {
            var before = IsKept(edge.WindingFirst, edge.WindingSecond, mode, firstFillRule, secondFillRule);
            var after = IsKept(edge.WindingFirst + edge.First, edge.WindingSecond + edge.Second, mode, firstFillRule, secondFillRule);
            if (before == after)
                continue;

            boundary.Add(before ? new Directed(edge.LowX, edge.LowY, edge.HighX, edge.HighY) : new Directed(edge.HighX, edge.HighY, edge.LowX, edge.LowY));
        }

        var directed = CollectionsMarshal.AsSpan(boundary);

        // The edges that leave each vertex, in the order of their indexes: the first one in the dictionary, then each one
        // links to the next one, so that a vertex does not need a list of its own
        var firstLeaving = new Dictionary<(long X, long Y), int>(directed.Length);
        var nextLeaving = new int[directed.Length];
        for (var i = directed.Length - 1; i >= 0; i--)
        {
            ref var first = ref CollectionsMarshal.GetValueRefOrAddDefault(firstLeaving, (directed[i].FromX, directed[i].FromY), out var exists);
            nextLeaving[i] = exists ? first : -1;
            first = i;
        }

        var used = new bool[directed.Length];
        var contour = new List<(long X, long Y)>();
        var steps = 0;
        for (var start = 0; start < directed.Length; start++)
        {
            if (used[start])
                continue;

            contour.Clear();
            var current = start;
            while (true)
            {
                if ((++steps & 63) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                ref readonly var edge = ref directed[current];
                used[current] = true;
                contour.Add((edge.FromX, edge.FromY));
                if (!firstLeaving.TryGetValue((edge.ToX, edge.ToY), out var firstCandidate))
                    break;

                var next = PickNext(directed, firstCandidate, nextLeaving, edge);
                if (used[next])
                    break;

                current = next;
            }

            AddLoops(contour, firstLeaving, nextLeaving, contours);
        }
    }

    /// <summary>
    /// Adds the loops of a contour: it is cut each time it comes back to a vertex it already has, as a ring cannot touch
    /// itself. A hole that touches the exterior ring, or another hole, is a loop of the contour that goes around both.
    /// </summary>
    private static void AddLoops(List<(long X, long Y)> contour, Dictionary<(long X, long Y), int> firstLeaving, int[] nextLeaving, List<(long X, long Y)[]> contours)
    {
        // Only a vertex that several edges leave can be there twice
        Dictionary<(long X, long Y), int>? indexes = null;
        var loop = new List<(long X, long Y)>(contour.Count);
        foreach (var point in contour)
        {
            if (nextLeaving[firstLeaving[point]] >= 0)
            {
                indexes ??= [];
                if (indexes.TryGetValue(point, out var index))
                {
                    var inner = loop.GetRange(index, loop.Count - index);
                    loop.RemoveRange(index, loop.Count - index);
                    foreach (var vertex in inner)
                    {
                        indexes.Remove(vertex);
                    }

                    contours.Add(GetContour(inner, firstLeaving, nextLeaving));
                }

                indexes[point] = loop.Count;
            }

            loop.Add(point);
        }

        contours.Add(GetContour(loop, firstLeaving, nextLeaving));
    }

    /// <summary>
    /// Picks the edge that continues a contour at the vertex an edge ends at: the first one found by turning from that
    /// edge around the vertex, through the area that is kept.
    /// </summary>
    private static int PickNext(ReadOnlySpan<Directed> directed, int firstCandidate, int[] nextLeaving, in Directed arriving)
    {
        var best = firstCandidate;
        var candidate = nextLeaving[firstCandidate];
        if (candidate < 0)
            return best;

        // The direction back along the edge the contour arrives by
        var backX = arriving.FromX - arriving.ToX;
        var backY = arriving.FromY - arriving.ToY;
        for (; candidate >= 0; candidate = nextLeaving[candidate])
        {
            if (IsBefore(directed[candidate], directed[best], backX, backY))
            {
                best = candidate;
            }
        }

        return best;
    }

    /// <summary>Gets a value indicating whether an edge is found before another one by turning from a direction around the vertex both leave.</summary>
    private static bool IsBefore(in Directed a, in Directed b, long backX, long backY)
    {
        var ax = a.ToX - a.FromX;
        var ay = a.ToY - a.FromY;
        var bx = b.ToX - b.FromX;
        var by = b.ToY - b.FromY;
        var partA = GetPart(ax, ay, backX, backY);
        var partB = GetPart(bx, by, backX, backY);
        if (partA != partB)
            return partA < partB;

        // In the same half turn: the one the other is reached from by turning the same way
        return ((Int128)bx * ay) - ((Int128)by * ax) > 0;

        static int GetPart(long x, long y, long backX, long backY)
        {
            // The sine and the cosine of the angle from the direction back to the edge, up to a positive factor
            var sine = ((Int128)x * backY) - ((Int128)y * backX);
            if (sine != 0)
                return sine > 0 ? 0 : 2;

            return ((Int128)x * backX) + ((Int128)y * backY) < 0 ? 1 : 3;
        }
    }

    private static bool IsKept(int first, int second, PolygonCombineMode mode, PolygonFillRule firstFillRule, PolygonFillRule secondFillRule)
    {
        var inFirst = IsInside(first, firstFillRule);
        var inSecond = IsInside(second, secondFillRule);
        return mode switch
        {
            PolygonCombineMode.Intersect => inFirst && inSecond,
            PolygonCombineMode.Exclude => inFirst && !inSecond,
            PolygonCombineMode.Xor => inFirst != inSecond,
            _ => inFirst || inSecond,
        };

        // A counter-clockwise ring, on a map whose y axis goes up, winds -1 times around the positions it encloses: the
        // edges go from their lowest end to their highest one, and the one on the left of such a ring goes down
        static bool IsInside(int winding, PolygonFillRule fillRule) => fillRule == PolygonFillRule.EvenOdd ? (winding & 1) != 0 : winding < 0;
    }

    /// <summary>
    /// Gets the vertices of a contour, from its bottom-left vertex, without the vertices that are on the segment between
    /// their neighbors, unless another contour touches it there. The contour goes through each vertex once.
    /// </summary>
    private static (long X, long Y)[] GetContour(List<(long X, long Y)> contour, Dictionary<(long X, long Y), int> firstLeaving, int[] nextLeaving)
    {
        // The contour starts at the same vertex whatever the edge it was followed from
        var count = contour.Count;
        var first = 0;
        for (var i = 1; i < count; i++)
        {
            if (Compare(contour[i], contour[first]) < 0)
            {
                first = i;
            }
        }

        var result = new List<(long X, long Y)>(count);
        for (var offset = 0; offset < count; offset++)
        {
            var i = (first + offset) % count;
            var previous = contour[(i + count - 1) % count];
            var point = contour[i];
            var next = contour[(i + 1) % count];
            var cross = ((Int128)(point.X - previous.X) * (next.Y - point.Y)) - ((Int128)(point.Y - previous.Y) * (next.X - point.X));
            var dot = ((Int128)(point.X - previous.X) * (next.X - point.X)) + ((Int128)(point.Y - previous.Y) * (next.Y - point.Y));
            if (cross == 0 && dot > 0 && nextLeaving[firstLeaving[point]] < 0)
                continue;

            result.Add(point);
        }

        return [.. result];

        static int Compare((long X, long Y) a, (long X, long Y) b) => a.Y != b.Y ? a.Y.CompareTo(b.Y) : a.X.CompareTo(b.X);
    }

    private interface IPairVisitor
    {
        /// <summary>Visits a pair of segments, which can be visited several times, with intervals of abscissas that do not overlap.</summary>
        /// <param name="firstIndex">The index of the segment that is first in the order of the sweep.</param>
        /// <param name="first">The segment that is first in the order of the sweep.</param>
        /// <param name="secondIndex">The index of the other segment.</param>
        /// <param name="second">The other segment.</param>
        /// <param name="left">The abscissa from which the segments may meet, included.</param>
        /// <param name="right">The abscissa to which the segments may meet, excluded.</param>
        /// <returns><see langword="false"/> to stop the sweep.</returns>
        bool Visit(int firstIndex, in Segment first, int secondIndex, in Segment second, long left, long right);
    }

    [StructLayout(LayoutKind.Auto)]
    private struct SlabVisitor<TVisitor>(Segment[] segments, int[] indexes, TVisitor visitor) : ISegmentPairVisitor
        where TVisitor : struct, IPairVisitor
    {
        public readonly TVisitor Visitor => visitor;

        public bool Visit(int first, int second, double left, double right) =>
            visitor.Visit(indexes[first], segments[first], indexes[second], segments[second], (long)left, (long)right);
    }

    /// <summary>A segment, and the number of segments of each source that have its ends and its direction.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Segment(long X0, long Y0, long X1, long Y1, int First, int Second)
    {
        /// <summary>The number of segments this one stands for: zero when it is merged into another one.</summary>
        public int Count => First + Second;

        public (long X0, long Y0, long X1, long Y1) Ends => (X0, Y0, X1, Y1);

        public bool HasSameEnds(in Segment other) => X0 == other.X0 && Y0 == other.Y0 && X1 == other.X1 && Y1 == other.Y1;
    }

    /// <summary>A segment in the order of the sweep: from the left of its bounds, then from the bottom of them, then by index.</summary>
    [StructLayout(LayoutKind.Auto)]
    [SuppressMessage("Design", "MA0097:A class that implements IComparable<T> or IComparable should override comparison operators", Justification = "Only sorted by Array.Sort, which compares by IComparable<T> without a delegate")]
    private readonly record struct SweepKey(long Start, long Low, int Index) : IComparable<SweepKey>
    {
        public int CompareTo(SweepKey other)
        {
            if (Start != other.Start)
                return Start.CompareTo(other.Start);

            return Low != other.Low ? Low.CompareTo(other.Low) : Index.CompareTo(other.Index);
        }
    }

    /// <summary>A point a segment is cut at, and its position along the segment.</summary>
    [StructLayout(LayoutKind.Auto)]
    [SuppressMessage("Design", "MA0097:A class that implements IComparable<T> or IComparable should override comparison operators", Justification = "Only sorted by Array.Sort, which compares by IComparable<T> without a delegate")]
    private readonly record struct Cut(int Segment, Int128 Position, long X, long Y) : IComparable<Cut>
    {
        /// <summary>Compares by segment, by position along it, then by coordinates.</summary>
        public int CompareTo(Cut other)
        {
            if (Segment != other.Segment)
                return Segment.CompareTo(other.Segment);

            if (Position != other.Position)
                return Position.CompareTo(other.Position);

            return X != other.X ? X.CompareTo(other.X) : Y.CompareTo(other.Y);
        }
    }

    /// <summary>A position along a segment, a fraction whose denominator is positive, and whether it is excluded: a bound of the positions within a square.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Entry(Int128 Numerator, Int128 Denominator, bool IsOpen)
    {
        public int CompareValue(Entry other) => (Numerator * other.Denominator).CompareTo(other.Numerator * Denominator);

        /// <summary>Compares two positions where a segment enters squares: an included one comes before an excluded one at the same place.</summary>
        public int CompareOrder(Entry other)
        {
            var order = CompareValue(other);
            return order != 0 ? order : IsOpen.CompareTo(other.IsOpen);
        }
    }

    /// <summary>Records where two segments are cut by each other, until there are a number of cuts.</summary>
    [StructLayout(LayoutKind.Auto)]
    private struct CutCollector(List<Cut> cuts, long maxCuts) : IPairVisitor
    {
        /// <summary>The number of cuts, counted for each pair of segments before they are merged.</summary>
        public long Count { get; private set; }

        public bool Visit(int firstIndex, in Segment first, int secondIndex, in Segment second, long left, long right)
        {
            var before = cuts.Count;
            AddCuts(firstIndex, first, secondIndex, second, cuts);

            // The cuts of a pair that is visited several times are kept once: at the abscissa of the first one
            if (cuts.Count > before && (cuts[before].X < left || cuts[before].X >= right))
            {
                cuts.RemoveRange(before, cuts.Count - before);
                return true;
            }

            Count += (long)(cuts.Count - before) * first.Count * second.Count;
            return Count < maxCuts;
        }
    }

    /// <summary>Records the points of the grid nearest to where two segments cross.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly struct CrossingCollector(HashSet<(long X, long Y)> points) : IPairVisitor
    {
        public bool Visit(int firstIndex, in Segment first, int secondIndex, in Segment second, long left, long right)
        {
            if (TryGetCrossing(first, second, out var x, out var y))
            {
                points.Add((x, y));
            }

            return true;
        }
    }

    /// <summary>Finds two segments that meet elsewhere than at their ends: they cross, or an end of one is on the other.</summary>
    [StructLayout(LayoutKind.Auto)]
    private struct PlanarityCheck : IPairVisitor
    {
        public bool IsViolated { get; private set; }

        public bool Visit(int firstIndex, in Segment first, int secondIndex, in Segment second, long left, long right)
        {
            IsViolated = TryGetCrossing(first, second, out _, out _) ||
                IsInside(first, second.X0, second.Y0) || IsInside(first, second.X1, second.Y1) ||
                IsInside(second, first.X0, first.Y0) || IsInside(second, first.X1, first.Y1);
            return !IsViolated;
        }
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Directed(long FromX, long FromY, long ToX, long ToY);

    [StructLayout(LayoutKind.Auto)]
    [SuppressMessage("Design", "MA0097:A class that implements IComparable<T> or IComparable should override comparison operators", Justification = "Only sorted by Array.Sort, which compares by IComparable<T> without a delegate")]
    [SuppressMessage("Design", "MA0096:A class that implements IComparable<T> should also implement IEquatable<T>", Justification = "Only sorted by Array.Sort, never compared for equality")]
    private struct Edge : IComparable<Edge>
    {
        public long LowX;
        public long LowY;
        public long HighX;
        public long HighY;

        /// <summary>The number of segments of the first path that go from the first end to the second one, less those that go the other way.</summary>
        public int First;
        public int Second;

        /// <summary>The winding number, around the first path, of the points on the left of the edge (under it when it is horizontal).</summary>
        public int WindingFirst;
        public int WindingSecond;

        public readonly bool IsHorizontal => LowY == HighY;

        /// <summary>Compares from the top-left end, then by the other end.</summary>
        public readonly int CompareTo(Edge other)
        {
            if (LowY != other.LowY)
                return LowY.CompareTo(other.LowY);

            if (LowX != other.LowX)
                return LowX.CompareTo(other.LowX);

            return HighY != other.HighY ? HighY.CompareTo(other.HighY) : HighX.CompareTo(other.HighX);
        }
    }

    /// <summary>Adds the segments of a ring, on the grid. A ring that does not end where it starts is closed.</summary>
    private static void AddRing(List<Segment> segments, IReadOnlyList<GeoPosition> ring, byte source)
    {
        if (ring.Count == 0)
            return;

        var startX = ToGrid(ring[0].Longitude);
        var startY = ToGrid(ring[0].Latitude);
        var x = startX;
        var y = startY;
        for (var i = 1; i <= ring.Count; i++)
        {
            long nextX;
            long nextY;
            if (i == ring.Count)
            {
                nextX = startX;
                nextY = startY;
            }
            else
            {
                nextX = ToGrid(ring[i].Longitude);
                nextY = ToGrid(ring[i].Latitude);
            }

            if (nextX != x || nextY != y)
            {
                segments.Add(new Segment(x, y, nextX, nextY, First: source == 0 ? 1 : 0, Second: source == 0 ? 0 : 1));
                x = nextX;
                y = nextY;
            }
        }
    }
}
