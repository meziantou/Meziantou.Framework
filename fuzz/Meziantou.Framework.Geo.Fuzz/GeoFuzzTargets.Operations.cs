using System.Globalization;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Geo.Internals;

namespace Meziantou.Framework.Geo.Fuzz;

public static partial class GeoFuzzTargets
{
    private const byte RingSeparator = 0xFF;
    private const byte GeometrySeparator = 0xFE;

    // The coordinates are signed bytes times a scale: whole degrees give collinear and overlapping edges, the grid of the
    // polygon combiner (1e-7) gives positions that snap together, and the large scale reaches the limit of the coordinates
    // Shapes a few units of the grid wide are cut at their own vertices again and again: their vertices drift by several
    // units, so the positions of the results are only checked for larger shapes
    private const double MinPositionCheckScale = 0.001;

    private static readonly double[] OperationScales = [1, 0.25, 1e-7, 3e-7, 0.001, 1.37, 700];

    private static readonly GeoProjection[] Projections =
    [
        new AzimuthalEquidistantProjection(),
        new AzimuthalEquidistantProjection { SouthPole = true },
        new AzimuthalEquidistantProjection { CentralMeridian = 135 },
        new AzimuthalEquidistantProjection { SouthPole = true, CentralMeridian = -60.5 },
        new EquirectangularProjection(),
        new MercatorProjection(),
        new EqualEarthProjection(),
        new AlbersProjection(),
        new AlbersProjection { Parallel1 = 45, Parallel2 = 45, CentralMeridian = 0 },
        new AlbersProjection { Parallel1 = -45, Parallel2 = -45, CentralMeridian = 0 },
    ];

    /// <summary>
    /// <c>scale, tolerance, west, south, east, north, positions</c>: the positions are pairs of signed bytes, times the
    /// scale <c>OperationScales[scale]</c>, with <c>0xFF</c> between the rings and <c>0xFE</c> between the two polygons.
    /// The operations do not throw for coordinates in their range. Repairing a repaired geometry keeps its area, and
    /// the areas of the boolean operations of the repaired polygons add up: |A ∪ B| + |A ∩ B| = |A| + |B| and
    /// |A \ B| = |A| - |A ∩ B|. A clipped geometry is in its box (to about two units of the grid of the polygon combiner,
    /// for shapes larger than a few units), a simplified line keeps a subset of the positions, and the vertices of a convex
    /// hull are the first positions of their coordinates. A ring of a repaired polygon, or of the result of a boolean
    /// operation, does not go twice through a position. The operations throw with a canceled token, and give the same
    /// results with another one.
    /// </summary>
    [FuzzTarget("geo-operations")]
    [FuzzSeedSource(nameof(GetOperationsSeeds))]
    internal static void OperationsTarget(byte scaleIndex, byte toleranceByte, ReadOnlySpan<byte> data)
    {
        var scale = FuzzReader.Pick(OperationScales, scaleIndex);
        var tolerance = toleranceByte * scale / 16;
        var box = ReadBox(ref data);
        box = new GeoBounds(box.West * scale, box.South * scale, box.East * scale, box.North * scale);
        var (firstRings, secondRings) = ReadPolygons(data, scale);
        if (firstRings.Count is 0)
            return;

        var first = new GeoPolygon(firstRings);
        var second = new GeoPolygon(secondRings);

        // The positions as a line, and the rings as a multi-line
        var line = new GeoLineString(firstRings.SelectMany(ring => ring));
        var lines = new GeoMultiLineString(firstRings.Select(ring => new GeoLineString(ring)));
        foreach (var geometry in new GeoGeometry[] { first, second, line, lines, new GeoMultiPoint(line.Positions), new GeoMultiPolygon([first, second]), new GeoGeometryCollection([first, line]) })
        {
            Exercise(geometry);
            FuzzAssert.Equal(Describe(geometry), Describe(geometry.Transform(position => position)), "The identity transform changes the geometry");
            AssertBoundaryLines(geometry);
            AssertClip(geometry, box, checkPositions: scale >= MinPositionCheckScale);
            AssertSimplify(geometry, tolerance, checkPositions: scale >= MinPositionCheckScale);
            AssertConvexHull(geometry);
            var valid = geometry.MakeValid();
            Exercise(valid);
            AssertSimpleRings(valid);
            foreach (var repairedLine in valid.GetSimpleGeometries().OfType<GeoLineString>())
            {
                FuzzAssert.True(repairedLine.Positions.Count >= 2 || line.Positions.Count is 1 || geometry is GeoMultiLineString, "MakeValid returns a line of a single position");
            }

            // The combiner cuts the edges at the vertices within 1.5 units of the grid: a sliver a unit or two wide can
            // disappear when a repaired polygon is repaired again, which hardly changes its area
            var revalid = valid.MakeValid();
            var validMargin = 1e-6 * (1 + GetPerimeter(valid)) * Math.Max(1, scale);
            FuzzAssert.True(Math.Abs(GetArea(valid) - GetArea(revalid)) <= validMargin, $"Repairing a repaired geometry changes its area: {Describe(valid)} becomes {Describe(revalid)}");
        }

        AssertSimplifiedLine(line, tolerance);
        AssertUnordered(line);
        AssertGeodesicBounds(line);

        var validFirst = first.MakeValid();
        var validSecond = second.MakeValid();
        var union = validFirst.Union(validSecond);
        var intersection = validFirst.Intersection(validSecond);
        var difference = validFirst.Difference(validSecond);
        foreach (var result in new[] { union, intersection, difference })
        {
            if (result is not null)
            {
                Exercise(result);
                AssertSimpleRings(result);
                FuzzAssert.True(result is GeoPolygon or GeoMultiPolygon, "A boolean operation does not return polygons");
                FuzzAssert.False(result.IsEmpty, "A boolean operation returns an empty geometry instead of null");
            }
        }

        var areaFirst = GetArea(validFirst);
        var areaSecond = GetArea(validSecond);
        var areaUnion = GetArea(union);
        var areaIntersection = GetArea(intersection);
        var areaDifference = GetArea(difference);
        var margin = 1e-6 * (1 + GetPerimeter(validFirst) + GetPerimeter(validSecond)) * Math.Max(1, scale);
        FuzzAssert.True(areaFirst >= -margin && areaSecond >= -margin, $"A repaired polygon has a negative area: {Format(areaFirst)}, {Format(areaSecond)}");
        FuzzAssert.True(Math.Abs(areaUnion + areaIntersection - areaFirst - areaSecond) <= margin, $"|A ∪ B| + |A ∩ B| ≠ |A| + |B|: {Format(areaUnion)} + {Format(areaIntersection)} ≠ {Format(areaFirst)} + {Format(areaSecond)}");
        FuzzAssert.True(Math.Abs(areaDifference - (areaFirst - areaIntersection)) <= margin, $"|A \\ B| ≠ |A| - |A ∩ B|: {Format(areaDifference)} ≠ {Format(areaFirst)} - {Format(areaIntersection)}");
        FuzzAssert.True(areaIntersection <= Math.Min(areaFirst, areaSecond) + margin, "The intersection is larger than a polygon");

        AssertCancellation(token => first.MakeValid(token), validFirst);
        AssertCancellation(token => validFirst.Union(validSecond, token), union);
        AssertCancellation(token => validFirst.Intersection(validSecond, token), intersection);
        AssertCancellation(token => validFirst.Difference(validSecond, token), difference);
        AssertCancellation(token => first.Clip(box, token), first.Clip(box));
        AssertCancellation(token => first.Simplify(tolerance, token), first.Simplify(tolerance));
        AssertCancellation(token => first.SplitAtAntimeridian(token), first.SplitAtAntimeridian());
    }

    /// <summary>
    /// <c>scale, tolerance, positions</c>, as for the target of the operations: the search structures of the operations, which
    /// large geometries use, agree with the comparison of all the segments and positions. The outlines are the same when
    /// the segments are searched in slabs from the first one. Two segments of the rings that are near each other are
    /// visited once at each abscissa that they share. The furthest position of a part of a line is the one that a loop
    /// finds, and the distance is the same with the trees of long edges.
    /// </summary>
    [FuzzTarget("geo-operations-indexes", MaxLength = 512)]
    [FuzzSeedSource(nameof(GetIndexesSeeds))]
    internal static void OperationsIndexesTarget(byte scaleIndex, byte toleranceByte, ReadOnlySpan<byte> data)
    {
        var scale = FuzzReader.Pick(OperationScales, scaleIndex);
        var (firstRings, secondRings) = ReadPolygons(data, scale);
        if (firstRings.Count is 0)
            return;

        foreach (var mode in Enum.GetValues<PolygonCombineMode>())
        {
            var expected = PolygonCombiner.Combine(firstRings, secondRings, mode, PolygonFillRule.EvenOdd, PolygonFillRule.CounterClockwise, CancellationToken.None);
            var actual = PolygonCombiner.Combine(firstRings, secondRings, mode, PolygonFillRule.EvenOdd, PolygonFillRule.CounterClockwise, maxComparisonsPerSegment: 0, CancellationToken.None);
            FuzzAssert.True(expected.Count == actual.Count && expected.Zip(actual).All(pair => pair.First.AsSpan().SequenceEqual(pair.Second)), $"The outline of {mode} is not the same when the segments are searched in slabs");
        }

        AssertSegmentPairs(firstRings, secondRings);
        GeoPosition[] positions = [.. firstRings.SelectMany(ring => ring)];
        AssertFurthestPositions(positions, toleranceByte * scale / 16);

        // On the globe
        if (scale > 0.25 || secondRings.Count is 0)
            return;

        var first = new GeoMultiLineString(firstRings.Select(ring => new GeoLineString(ring)));
        var second = new GeoMultiLineString(secondRings.Select(ring => new GeoLineString(ring)));
        var distance = GeoDistance.GetDistance(first, second, CancellationToken.None);
        var indexedDistance = GeoDistance.GetDistance(first, second, maxOperationsPerItem: 0, CancellationToken.None);
        FuzzAssert.True(distance.HasValue == indexedDistance.HasValue && Math.Abs(distance.GetValueOrDefault() - indexedDistance.GetValueOrDefault()) <= 1e-4, $"The distance {distance} is {indexedDistance} with the trees of long edges");
    }

    private static void AssertCancellation(Func<CancellationToken, GeoGeometry?> operation, GeoGeometry? expected)
    {
        try
        {
            operation(new CancellationToken(canceled: true));
            FuzzAssert.Fail("An operation ignores a canceled token");
        }
        catch (OperationCanceledException)
        {
        }

        using var cancellationTokenSource = new CancellationTokenSource();
        var actual = operation(cancellationTokenSource.Token);
        FuzzAssert.Equal(expected is null ? "null" : Describe(expected), actual is null ? "null" : Describe(actual), "An operation has another result with a token");
    }

    private static void AssertSegmentPairs(List<GeoPosition[]> firstRings, List<GeoPosition[]> secondRings)
    {
        // In units of the grid, as the combiner does
        var items = new List<SegmentPairFinder<PairVisitor>.Item>();
        foreach (var (ring, isSecondSet) in firstRings.Select(ring => (ring, false)).Concat(secondRings.Select(ring => (ring, true))))
        {
            for (var i = 1; i < ring.Length; i++)
            {
                items.Add(new(PolygonCombiner.ToGrid(ring[i - 1].Longitude), PolygonCombiner.ToGrid(ring[i - 1].Latitude), PolygonCombiner.ToGrid(ring[i].Longitude), PolygonCombiner.ToGrid(ring[i].Latitude), isSecondSet));
            }
        }

        var visits = new List<(int First, int Second, double Left, double Right)>();
        new SegmentPairFinder<PairVisitor>([.. items], reach: 2, new PairVisitor(visits), CancellationToken.None).Run();
        var intervals = visits.ToLookup(visit => (visit.First, visit.Second));
        foreach (var pair in intervals)
        {
            var end = double.NegativeInfinity;
            foreach (var (_, _, left, right) in pair.OrderBy(visit => visit.Left))
            {
                FuzzAssert.True(left >= end && right > left, "A pair of segments is visited twice at the same abscissa");
                end = right;
            }
        }

        // The segments that share an end are near each other there
        for (var i = 0; i < items.Count; i++)
        {
            for (var j = i + 1; j < items.Count; j++)
            {
                var (a, b) = (items[i], items[j]);
                if (secondRings.Count > 0 && firstRings.Count > 0 && items.Exists(item => item.IsSecondSet) && a.IsSecondSet == b.IsSecondSet)
                    continue;

                foreach (var (x, y) in new[] { (a.X0, a.Y0), (a.X1, a.Y1) })
                {
                    if ((x, y) == (b.X0, b.Y0) || (x, y) == (b.X1, b.Y1))
                    {
                        FuzzAssert.True(intervals[(i, j)].Any(visit => visit.Left <= x && x < visit.Right), $"The segments {i} and {j}, which meet at ({Format(x)}, {Format(y)}), are not visited there");
                    }
                }
            }
        }
    }

    private static void AssertFurthestPositions(GeoPosition[] positions, double tolerance)
    {
        if (positions.Length < 2)
            return;

        var finder = new FurthestPositionFinder(positions);
        var squaredTolerance = tolerance * tolerance;
        for (var start = 0; start < positions.Length - 1; start += 1 + (positions.Length / 16))
        {
            for (var end = start + 1; end < positions.Length; end += 1 + (positions.Length / 16))
            {
                var expected = -1;
                var max = squaredTolerance;
                for (var i = start + 1; i < end; i++)
                {
                    var distance = GeoOperations.SquaredDistanceToSegment(positions[i], positions[start], positions[end]);
                    if (distance > max)
                    {
                        (expected, max) = (i, distance);
                    }
                }

                FuzzAssert.Equal(expected, finder.Find(start, end, squaredTolerance), $"The furthest position between {start} and {end} is not the one of a loop");
            }
        }
    }

    // The seeds of the operations without their box, and shapes with enough long edges to be in trees
    private static IEnumerable<(string Name, byte[] Data)> GetIndexesSeeds()
    {
        foreach (var (name, data) in GetOperationsSeeds())
        {
            yield return (name, data.Length > 6 ? [data[0], data[1], .. data.AsSpan(6)] : data);
        }

        var comb = new List<byte>();
        var obliqueComb = new List<byte>();
        for (var i = 0; i < 30; i++)
        {
            var x = (i * 4) - 60;
            comb.AddRange([(byte)x, unchecked((byte)-100), (byte)x, 100, (byte)(x + 1), 100, (byte)(x + 1), unchecked((byte)-100)]);
            obliqueComb.AddRange([(byte)(x - 40), unchecked((byte)-100), (byte)(x + 40), 100, (byte)(x + 41), 100, (byte)(x - 39), unchecked((byte)-100)]);
        }

        yield return ("comb", [4, 8, .. comb]);
        yield return ("oblique-comb", [4, 8, .. obliqueComb]);
        yield return ("two-combs", [4, 8, .. comb, GeometrySeparator, .. obliqueComb]);

        var zigzag = new List<byte>();
        var parallel = new List<byte>();
        for (var i = 0; i < 100; i++)
        {
            zigzag.AddRange([(byte)(i + 1), (byte)((i % 2) * 20)]);
        }

        for (var i = 0; i < 40; i++)
        {
            if (i is 20)
            {
                parallel.Add(GeometrySeparator);
            }

            parallel.AddRange([(byte)(i - 60), unchecked((byte)-50), (byte)(i + 20), 50, RingSeparator]);
        }

        yield return ("zigzag", [1, 20, .. zigzag]);
        yield return ("parallel-lines", [1, 0, .. parallel]);
    }

    private readonly struct PairVisitor(List<(int First, int Second, double Left, double Right)> visits) : ISegmentPairVisitor
    {
        public bool Visit(int first, int second, double left, double right)
        {
            visits.Add((first, second, left, right));
            return true;
        }
    }

    /// <summary>
    /// <c>projection, longitude (8 bytes), latitude (8 bytes)</c>: the doubles are little-endian. Projecting a position and
    /// inverting the result gives the position back, and inverting any point never throws.
    /// </summary>
    [FuzzTarget("geo-projection")]
    [FuzzSeedSource(nameof(GetProjectionSeeds))]
    internal static void ProjectionTarget(byte projectionIndex, ReadOnlySpan<byte> data)
    {
        var projection = FuzzReader.Pick(Projections, projectionIndex);
        var x = ReadDouble(ref data);
        var y = ReadDouble(ref data);

        if (projection.Invert(x, y) is { } inverted)
        {
            FuzzAssert.True(double.IsFinite(inverted.Longitude) && Math.Abs(inverted.Longitude) <= 180 && double.IsFinite(inverted.Latitude) && Math.Abs(inverted.Latitude) <= 90, "Invert returns a position outside of the globe");

            // The position is the one of the point; the edges of the map have a margin. The two sides of the meridian opposite to
            // the center of an Albers projection are the two edges of the map, so a point there can be projected to the other edge.
            if (projection is EquirectangularProjection or MercatorProjection or EqualEarthProjection
                || (projection is AlbersProjection albers && Math.Abs(Math.IEEERemainder(inverted.Longitude - albers.CentralMeridian, 360)) < 180 - 1e-6))
            {
                var (reprojectedX, reprojectedY) = projection.Project(inverted);
                FuzzAssert.True(Math.Abs(reprojectedX - x) <= 1e-5 && Math.Abs(reprojectedY - y) <= 1e-5, $"The position {Describe(inverted)} of the point ({Format(x)}, {Format(y)}) projects to ({Format(reprojectedX)}, {Format(reprojectedY)})");
            }
        }

        // The same bytes, as a position on the globe
        if (!double.IsFinite(x) || !double.IsFinite(y))
            return;

        var longitude = Math.IEEERemainder(x, 360);
        var latitude = Math.Clamp(Math.IEEERemainder(y, 180), -projection.MaxLatitude, projection.MaxLatitude);
        var (px, py) = projection.Project(longitude, latitude);
        FuzzAssert.True(double.IsFinite(px) && double.IsFinite(py), "A position of the globe projects to a point that is not finite");
        if (projection.Invert(px, py) is not { } back)
        {
            // Only the projections without an inverse may return null
            FuzzAssert.True(projection is AlbersProjection, $"The projected position ({Format(longitude)}, {Format(latitude)}) cannot be inverted");
            return;
        }

        // The formulas lose precision near the poles: 1e-5° is about a meter
        FuzzAssert.True(Math.Abs(back.Latitude - latitude) <= 1e-5, $"Inverting the projected position ({Format(longitude)}, {Format(latitude)}) gives the latitude {Format(back.Latitude)}");

        // At a pole, every longitude is the same position
        if (Math.Abs(latitude) < 90 - 1e-6 && !(projection is AzimuthalEquidistantProjection && Math.Abs(latitude) > 89.9))
        {
            var difference = Math.Abs(Math.IEEERemainder(back.Longitude - longitude, 360));
            FuzzAssert.True(difference <= 1e-5, $"Inverting the projected position ({Format(longitude)}, {Format(latitude)}) gives the longitude {Format(back.Longitude)}");
        }
    }

    private static double ReadDouble(ref ReadOnlySpan<byte> data)
    {
        Span<byte> bytes = stackalloc byte[8];
        for (var i = 0; i < 8; i++)
        {
            bytes[i] = FuzzReader.ReadByte(ref data);
        }

        return BitConverter.ToDouble(bytes);
    }

    private static (List<GeoPosition[]> First, List<GeoPosition[]> Second) ReadPolygons(ReadOnlySpan<byte> data, double scale)
    {
        var first = new List<GeoPosition[]>();
        var second = new List<GeoPosition[]>();
        var rings = first;
        var ring = new List<GeoPosition>();
        for (var i = 0; i < data.Length; i++)
        {
            if (data[i] is RingSeparator or GeometrySeparator)
            {
                if (ring.Count > 0)
                {
                    rings.Add([.. ring]);
                    ring.Clear();
                }

                if (data[i] is GeometrySeparator)
                {
                    rings = second;
                }

                continue;
            }

            if (i + 1 >= data.Length || data[i + 1] is RingSeparator or GeometrySeparator)
                continue;

            ring.Add(new GeoPosition((sbyte)data[i] * scale, (sbyte)data[i + 1] * scale));
            i++;
        }

        if (ring.Count > 0)
        {
            rings.Add([.. ring]);
        }

        return (first, second);
    }

    private static void AssertBoundaryLines(GeoGeometry geometry)
    {
        var rings = geometry.GetSimpleGeometries().OfType<GeoPolygon>().SelectMany(polygon => polygon.Rings).Count(ring => ring.Count > 0);
        var boundaries = geometry.GetBoundaryLines().ToList();
        FuzzAssert.Equal(rings, boundaries.Count, "GetBoundaryLines does not return a line per ring");
        FuzzAssert.True(boundaries.All(boundary => boundary.Positions[0] == boundary.Positions[^1]), "A boundary line is not closed");
    }

    private static void AssertUnordered(GeoLineString line)
    {
        var label = new GeoMultiPoint(line.Positions).LabelPosition;
        FuzzAssert.Equal(label, new GeoMultiPoint(line.Positions.Reverse()).LabelPosition, "The label of points depends on their order");
        FuzzAssert.False(line.Positions is Array, "The positions of a line can be modified");
    }

    private static void AssertGeodesicBounds(GeoLineString line)
    {
        // Latitudes past the poles are not on the globe
        if (line.Positions.Any(position => Math.Abs(position.Latitude) > 90 || Math.Abs(position.Longitude) > 180))
            return;

        var points = new GeoMultiPoint(line.Positions);
        FuzzAssert.True(points.GetBounds(GeoEdgeType.Geodesic) is { } bounds && line.Positions.All(position => Math.Abs(position.Latitude) is 90 || bounds.Contains(position)), "The geodesic bounds do not contain the points");
    }

    private static void AssertClip(GeoGeometry geometry, GeoBounds box, bool checkPositions)
    {
        var clipped = geometry.Clip(box);
        if (clipped is null)
        {
            // A line with a position in the box has at least this position in common with it
            FuzzAssert.False(geometry is GeoLineString or GeoMultiLineString && geometry.GetPositions().Any(box.Contains), "Clip drops a position of a line that is in the box");
            return;
        }

        Exercise(clipped);
        FuzzAssert.False(clipped.IsEmpty, "Clip returns an empty geometry instead of null");
        if (!checkPositions)
            return;

        // The polygons are snapped to the grid of 1e-7°: the combiner cuts a segment at the points within 1.5 units of
        // it, so a vertex can move by about two units. The lines are cut by interpolation.
        const double Margin = 2.5e-7;
        foreach (var position in clipped.GetPositions())
        {
            var inside = position.Longitude >= box.West - Margin && position.Longitude <= box.East + Margin && position.Latitude >= box.South - Margin && position.Latitude <= box.North + Margin;
            FuzzAssert.True(inside, $"Clip returns the position {Describe(position)} outside of the box");
        }
    }

    private static void AssertSimplify(GeoGeometry geometry, double tolerance, bool checkPositions)
    {
        var simplified = geometry.Simplify(tolerance);
        if (simplified is null)
            return;

        Exercise(simplified);
        if (simplified is GeoPoint or GeoMultiPoint)
        {
            FuzzAssert.Equal(Describe(geometry), Describe(simplified), "Simplify changes the points");
        }

        if (checkPositions && geometry.GetBounds() is { } bounds && simplified.GetBounds() is { } simplifiedBounds)
        {
            const double Margin = 2.5e-7;
            FuzzAssert.True(simplifiedBounds.West >= bounds.West - Margin && simplifiedBounds.East <= bounds.East + Margin && simplifiedBounds.South >= bounds.South - Margin && simplifiedBounds.North <= bounds.North + Margin, "The simplified geometry is outside of the bounds of the geometry");
        }
    }

    /// <summary>
    /// The vertices of the convex hull are the first positions of their coordinates, its first vertex is the westernmost
    /// position (the southernmost of them), and a flat hull ends at the easternmost one (the northernmost of them). The
    /// positions are checked once more with their index as altitude, so that the positions of equal coordinates differ.
    /// </summary>
    private static void AssertConvexHull(GeoGeometry geometry)
    {
        AssertConvexHullVertices(geometry);
        AssertConvexHullVertices(new GeoMultiPoint(geometry.GetPositions().Select((position, index) => position with { Altitude = index })));

        static void AssertConvexHullVertices(GeoGeometry geometry)
        {
            var positions = geometry.GetPositions()
                .DistinctBy(position => (position.Longitude, position.Latitude))
                .OrderBy(position => position.Longitude)
                .ThenBy(position => position.Latitude)
                .ToList();
            var hull = geometry.ConvexHull();
            IReadOnlyList<GeoPosition> vertices;
            switch (positions.Count, hull)
            {
                case (0, _):
                    FuzzAssert.True(hull is null, "The convex hull of a geometry without positions is not null");
                    return;

                case (1, _):
                    FuzzAssert.True(hull is GeoPoint point && point.Position == positions[0], $"The convex hull of a single position is not that position: {Describe(hull)}");
                    return;

                case (_, GeoLineString line):
                    vertices = line.Positions;
                    FuzzAssert.True(vertices.Count is 2 && vertices[1] == positions[^1], $"The flat convex hull does not end at the easternmost position: {Describe(hull)}");
                    break;

                case (_, GeoPolygon polygon):
                    vertices = polygon.Rings[0];
                    FuzzAssert.True(polygon.Rings.Count is 1 && vertices.Count >= 4 && vertices[0] == vertices[^1], $"The convex hull is not a closed ring: {Describe(hull)}");
                    break;

                default:
                    FuzzAssert.Fail($"The convex hull of several positions is not a line or a polygon: {Describe(hull)}");
                    return;
            }

            FuzzAssert.True(vertices[0] == positions[0], $"The convex hull does not start at the westernmost position: {Describe(hull)}");
            var firstPositions = positions.ToHashSet();
            FuzzAssert.True(vertices.All(firstPositions.Contains), $"A vertex of the convex hull is not the first position of its coordinates: {Describe(hull)}");
        }
    }

    /// <summary>The Douglas–Peucker algorithm keeps the ends of the line and a subset of its positions, in order.</summary>
    private static void AssertSimplifiedLine(GeoLineString line, double tolerance)
    {
        if (line.Simplify(tolerance) is not GeoLineString simplified)
            return;

        var positions = line.Positions;
        FuzzAssert.Equal(Describe(positions[0]), Describe(simplified.Positions[0]), "The simplified line does not start at the start of the line");
        FuzzAssert.Equal(Describe(positions[^1]), Describe(simplified.Positions[^1]), "The simplified line does not end at the end of the line");
        var index = 0;
        foreach (var position in simplified.Positions)
        {
            while (index < positions.Count && positions[index] != position)
            {
                index++;
            }

            FuzzAssert.True(index < positions.Count, $"The simplified line has the position {Describe(position)} that is not a position of the line, in order");
        }
    }

    /// <summary>The area of polygons on a plane, in square degrees: the exterior rings add theirs, the holes remove theirs.</summary>
    private static double GetArea(GeoGeometry? geometry)
    {
        if (geometry is null)
            return 0;

        var area = 0.0;
        foreach (var polygon in geometry.GetSimpleGeometries().OfType<GeoPolygon>())
        {
            for (var i = 0; i < polygon.Rings.Count; i++)
            {
                var ring = Math.Abs(GetSignedArea(polygon.Rings[i]));
                area += i is 0 ? ring : -ring;
            }
        }

        return area;
    }

    private static double GetSignedArea(IReadOnlyList<GeoPosition> ring)
    {
        var area = 0.0;
        for (var i = 0; i < ring.Count; i++)
        {
            var a = ring[i];
            var b = ring[(i + 1) % ring.Count];
            area += (a.Longitude * b.Latitude) - (b.Longitude * a.Latitude);
        }

        return area / 2;
    }

    private static double GetPerimeter(GeoGeometry geometry)
    {
        var perimeter = 0.0;
        foreach (var polygon in geometry.GetSimpleGeometries().OfType<GeoPolygon>())
        {
            foreach (var ring in polygon.Rings)
            {
                for (var i = 0; i < ring.Count; i++)
                {
                    var a = ring[i];
                    var b = ring[(i + 1) % ring.Count];
                    perimeter += Math.Abs(a.Longitude - b.Longitude) + Math.Abs(a.Latitude - b.Latitude);
                }
            }
        }

        return perimeter;
    }

    private static string Format(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    private static IEnumerable<(string Name, byte[] Data)> GetOperationsSeeds()
    {
        // Two overlapping squares, a square with a hole, a bow-tie, a hole outside its exterior, collinear edges, spikes
        yield return ("overlapping-squares", [0, 8, 0, 0, 0, 0, 10, 0, 10, 10, 0, 10, GeometrySeparator, 5, 5, 15, 5, 15, 15, 5, 15]);
        yield return ("hole", [0, 4, 0xF6, 0xF6, 5, 5, 0, 0, 20, 0, 20, 20, 0, 20, 0, 0, RingSeparator, 5, 5, 5, 10, 10, 10, 10, 5, 5, 5, GeometrySeparator, 10, 0, 30, 0, 30, 30, 10, 30]);
        yield return ("bow-tie", [1, 16, 0, 0, 8, 8, 0, 0, 10, 10, 10, 0, 0, 10, GeometrySeparator, 0, 0, 10, 0, 0, 10]);
        yield return ("hole-outside", [0, 1, 0, 0, 50, 50, 0, 0, 4, 0, 4, 4, 0, 4, RingSeparator, 10, 10, 12, 10, 12, 12, 10, 12, GeometrySeparator, 2, 2, 11, 2, 11, 11, 2, 11]);
        yield return ("collinear", [0, 2, 0, 0, 3, 3, 0, 0, 1, 0, 2, 0, 3, 0, 3, 3, 2, 3, 0, 3, 0, 0, GeometrySeparator, 1, 0, 2, 0, 2, 3, 1, 3]);
        yield return ("grid", [2, 3, 0, 0, 2, 2, 0, 0, 3, 0, 3, 3, 0, 3, GeometrySeparator, 1, 1, 4, 1, 4, 4, 1, 4]);
        yield return ("spike", [4, 40, 0x9C, 0x9C, 100, 100, 0, 0, 100, 0, 50, 1, 50, 100, 49, 1, 0, 0, GeometrySeparator, 0x9C, 0x9C, 0x7F, 0x9C, 0x7F, 0x7F]);
        yield return ("large", [6, 1, 0x81, 0x81, 0x7F, 0x7F, 0x81, 0x81, 0x7F, 0x81, 0x7F, 0x7F, 0x81, 0x7F, GeometrySeparator, 0, 0, 0x7F, 0, 0, 0x7F]);

        // A ring that zigzags, then goes over a line that crosses the zigzags many times
        var repeatedLine = new List<byte> { 0, 4, 1, 1, 8, 20 };
        for (byte i = 0; i < 40; i++)
        {
            repeatedLine.AddRange([0, i, 10, i]);
        }

        for (var i = 0; i < 80; i++)
        {
            repeatedLine.AddRange([5, i % 2 is 0 ? (byte)0x80 : (byte)50]);
        }

        repeatedLine.AddRange([GeometrySeparator, 1, 1, 8, 1, 8, 30, 1, 30]);
        yield return ("line-gone-over-many-times", repeatedLine.ToArray());
    }

    private static IEnumerable<(string Name, byte[] Data)> GetProjectionSeeds()
    {
        // The points at the height of the center of the cone of the Albers projections of a single parallel, and past it
        foreach (var index in new[] { 8, 9 })
        {
            var n = Math.Sin((index is 8 ? 45 : -45) * Math.PI / 180);
            var (x, _) = Projections[index].Project(90 / n, index is 8 ? 20 : -20);
            var y = Math.Sqrt(1 + (n * n)) / n;
            yield return ($"albers-center-{index.ToString(CultureInfo.InvariantCulture)}", [(byte)index, .. BitConverter.GetBytes(x), .. BitConverter.GetBytes(y)]);
            yield return ($"albers-past-the-center-{index.ToString(CultureInfo.InvariantCulture)}", [(byte)index, .. BitConverter.GetBytes(0d), .. BitConverter.GetBytes(y + (0.5 * Math.Sign(n)))]);
        }

        (double Longitude, double Latitude)[] positions = [(0, 0), (2.35, 48.86), (-180, 90), (179.999, -89.999), (135, 0), (-60.5, -90), (45, 85.05112878), (-96, 29.5)];
        for (var projection = 0; projection < Projections.Length; projection++)
        {
            for (var i = 0; i < positions.Length; i++)
            {
                yield return (
                    string.Create(CultureInfo.InvariantCulture, $"projection-{projection}-{i}"),
                    (byte[])[(byte)projection, .. BitConverter.GetBytes(positions[i].Longitude), .. BitConverter.GetBytes(positions[i].Latitude)]);
            }
        }
    }
}
