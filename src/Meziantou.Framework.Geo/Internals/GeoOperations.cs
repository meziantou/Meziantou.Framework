namespace Meziantou.Framework.Geo.Internals;

/// <summary>The geometry operations: repair, clip, simplify, and the boolean operations on polygons.</summary>
internal static class GeoOperations
{
    /// <summary>The number of comparisons, for each position of a line, after which <see cref="FurthestPositionFinder"/> replaces them.</summary>
    private const int MaxComparisonsPerPosition = 64;

    public static GeoGeometry MakeValid(GeoGeometry geometry, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateCoordinates(geometry, paramName: null);
        return MakeValidCore(geometry, cancellationToken);
    }

    private static GeoGeometry MakeValidCore(GeoGeometry geometry, CancellationToken cancellationToken) => geometry switch
    {
        GeoPolygon polygon => ToGeometry(RepairPolygon(polygon, cancellationToken), asMultiPolygon: false, cancellationToken),
        GeoMultiPolygon multiPolygon => ToGeometry(RepairMultiPolygon(multiPolygon.Polygons, cancellationToken), asMultiPolygon: true, cancellationToken),
        GeoLineString lineString => RepairLine(lineString),
        GeoMultiLineString multiLineString => new GeoMultiLineString(multiLineString.LineStrings.Select(RepairLine)),
        GeoGeometryCollection collection => new GeoGeometryCollection(collection.Geometries.Select(part => MakeValidCore(part, cancellationToken))),
        _ => geometry,
    };

    // A line must have two positions: when they are all the same, the first and the last ones are kept
    private static GeoLineString RepairLine(GeoLineString lineString)
    {
        var positions = RemoveDuplicates(lineString.Positions);
        return GeoLineString.FromOwnedArray(positions.Length is 1 && lineString.Positions.Count > 1 ? [positions[0], lineString.Positions[^1]] : positions);
    }

    public static GeoGeometry? Clip(GeoGeometry geometry, GeoBounds bounds, CancellationToken cancellationToken)
    {
        if (!(bounds.West <= bounds.East && bounds.South <= bounds.North))
            throw new ArgumentException("The box must have its west side before its east side and its south side below its north side.", nameof(bounds));

        if (!IsSupported(bounds.West) || !IsSupported(bounds.East) || !IsSupported(bounds.South) || !IsSupported(bounds.North))
            throw new ArgumentException(UnsupportedCoordinateMessage, nameof(bounds));

        ValidateCoordinates(geometry, paramName: null);
        return ClipCore(geometry, bounds, cancellationToken);
    }

    private static GeoGeometry? ClipCore(GeoGeometry geometry, GeoBounds bounds, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (geometry.GetBounds() is not { } geometryBounds)
            return null;

        if (Contains(bounds, geometryBounds))
            return geometry;

        if (!Intersects(bounds, geometryBounds))
            return null;

        switch (geometry)
        {
            case GeoPoint point:
                return IsInside(bounds, point.Position) ? point : null;

            case GeoMultiPoint multiPoint:
                var positions = multiPoint.PositionArray.Where(position => IsInside(bounds, position)).ToArray();
                return positions.Length == 0 ? null : new GeoMultiPoint(positions);

            case GeoLineString lineString:
                return ClipLines([lineString], bounds, asMultiLineString: false);

            case GeoMultiLineString multiLineString:
                return ClipLines(multiLineString.LineStringArray, bounds, asMultiLineString: true);

            case GeoPolygon or GeoMultiPolygon:
                var rectangle = new[] { new GeoPosition(bounds.West, bounds.South), new GeoPosition(bounds.East, bounds.South), new GeoPosition(bounds.East, bounds.North), new GeoPosition(bounds.West, bounds.North) };
                var contours = PolygonCombiner.Combine(GetOrientedRings(geometry), [rectangle], PolygonCombineMode.Intersect, PolygonFillRule.CounterClockwise, PolygonFillRule.CounterClockwise, cancellationToken);
                return contours.Count == 0 ? null : ToGeometry(contours, asMultiPolygon: geometry is GeoMultiPolygon, cancellationToken);

            case GeoGeometryCollection collection:
                var clipped = collection.Geometries.Select(part => ClipCore(part, bounds, cancellationToken)).OfType<GeoGeometry>().ToArray();
                return clipped.Length == 0 ? null : new GeoGeometryCollection(clipped);

            default:
                return geometry;
        }
    }

    public static GeoGeometry? Simplify(GeoGeometry geometry, double tolerance, CancellationToken cancellationToken)
    {
        if (!(tolerance >= 0) || double.IsInfinity(tolerance))
            throw new ArgumentOutOfRangeException(nameof(tolerance), tolerance, "The tolerance must be a finite number that is not negative.");

        cancellationToken.ThrowIfCancellationRequested();
        if (tolerance == 0)
            return geometry;

        ValidateCoordinates(geometry, paramName: null);
        return SimplifyCore(geometry, tolerance, cancellationToken);
    }

    public static GeoGeometry? Combine(GeoGeometry first, GeoGeometry second, PolygonCombineMode mode, string paramName, CancellationToken cancellationToken)
    {
        if (!IsPolygonal(first))
            throw new InvalidOperationException("The boolean operations only apply to polygons, multi-polygons and collections of polygons.");

        if (!IsPolygonal(second))
            throw new ArgumentException("The boolean operations only apply to polygons, multi-polygons and collections of polygons.", paramName);

        cancellationToken.ThrowIfCancellationRequested();
        ValidateCoordinates(first, paramName: null);
        ValidateCoordinates(second, paramName);
        var contours = PolygonCombiner.Combine(GetOrientedRings(first), GetOrientedRings(second), mode, PolygonFillRule.CounterClockwise, PolygonFillRule.CounterClockwise, cancellationToken);
        return contours.Count == 0 ? null : ToGeometry(contours, asMultiPolygon: false, cancellationToken);
    }

    public static GeoGeometry Transform(GeoGeometry geometry, Func<GeoPosition, GeoPosition> transform) => geometry switch
    {
        GeoPoint point => new GeoPoint(transform(point.Position)),
        GeoMultiPoint multiPoint => new GeoMultiPoint(multiPoint.Positions.Select(transform)),
        GeoLineString lineString => new GeoLineString(lineString.Positions.Select(transform)),
        GeoMultiLineString multiLineString => new GeoMultiLineString(multiLineString.LineStrings.Select(lineString => new GeoLineString(lineString.Positions.Select(transform)))),
        GeoPolygon polygon => TransformPolygon(polygon, transform),
        GeoMultiPolygon multiPolygon => new GeoMultiPolygon(multiPolygon.Polygons.Select(polygon => TransformPolygon(polygon, transform))),
        GeoGeometryCollection collection => new GeoGeometryCollection(collection.Geometries.Select(part => Transform(part, transform))),
        _ => geometry,
    };

    public static IEnumerable<GeoLineString> GetBoundaryLines(GeoGeometry geometry)
    {
        foreach (var simple in geometry.GetSimpleGeometries())
        {
            if (simple is not GeoPolygon polygon)
                continue;

            foreach (var ring in polygon.Rings)
            {
                if (ring.Count == 0)
                    continue;

                yield return new GeoLineString(IsClosed(ring) ? ring : [.. ring, ring[0]]);
            }
        }
    }

    private const string UnsupportedCoordinateMessage = "The coordinates must be numbers between -100,000 and 100,000: the operations work on longitudes and latitudes, in degrees.";

    private static bool IsSupported(double value) => Math.Abs(value) <= PolygonCombiner.MaxCoordinate;

    /// <summary>Checks that the polygons of a geometry fit on the grid of the combiner; the other geometries are not moved to it.</summary>
    internal static void ValidateCoordinates(GeoGeometry geometry, string? paramName)
    {
        foreach (var simple in geometry.GetSimpleGeometries())
        {
            if (simple is GeoPolygon polygon && !AreSupported(polygon))
            {
                if (paramName is null)
                    throw new InvalidOperationException(UnsupportedCoordinateMessage);

                throw new ArgumentException(UnsupportedCoordinateMessage, paramName);
            }
        }
    }

    private static bool AreSupported(GeoPolygon polygon)
    {
        foreach (var ring in polygon.RingArrays)
        {
            foreach (ref readonly var position in ring.AsSpan())
            {
                if (!IsSupported(position.Longitude) || !IsSupported(position.Latitude))
                    return false;
            }
        }

        return true;
    }

    private static GeoPolygon TransformPolygon(GeoPolygon polygon, Func<GeoPosition, GeoPosition> transform) => new(polygon.Rings.Select(ring => ring.Select(transform)));

    private static GeoGeometry? SimplifyCore(GeoGeometry geometry, double tolerance, CancellationToken cancellationToken)
    {
        switch (geometry)
        {
            case GeoLineString lineString:
                var line = SimplifyLine(lineString.Positions, tolerance, cancellationToken);
                return IsCollapsed(line) ? null : new GeoLineString(line);

            case GeoMultiLineString multiLineString:
                var lines = multiLineString.LineStrings
                    .Select(part => SimplifyLine(part.Positions, tolerance, cancellationToken))
                    .Where(part => !IsCollapsed(part))
                    .Select(part => new GeoLineString(part))
                    .ToArray();
                return lines.Length == 0 ? null : new GeoMultiLineString(lines);

            case GeoPolygon polygon:
                return SimplifyPolygon(polygon, tolerance, cancellationToken) is { } simplified ? NullWhenEmpty(MakeValid(simplified, cancellationToken)) : null;

            case GeoMultiPolygon multiPolygon:
                var polygons = multiPolygon.Polygons.Select(part => SimplifyPolygon(part, tolerance, cancellationToken)).OfType<GeoPolygon>().ToArray();
                return polygons.Length == 0 ? null : NullWhenEmpty(MakeValid(new GeoMultiPolygon(polygons), cancellationToken));

            case GeoGeometryCollection collection:
                var parts = collection.Geometries.Select(part => SimplifyCore(part, tolerance, cancellationToken)).OfType<GeoGeometry>().ToArray();
                return parts.Length == 0 ? null : new GeoGeometryCollection(parts);

            default:
                return geometry;
        }

        static GeoGeometry? NullWhenEmpty(GeoGeometry geometry) => geometry.IsEmpty ? null : geometry;

        // The two ends of a closed line are the same position
        static bool IsCollapsed(List<GeoPosition> line) => line.Count < 2 || (line.Count is 2 && IsSameLocation(line[0], line[1]));
    }

    /// <summary>Simplifies the rings of a polygon, without repairing it: the rings that collapse are dropped, and the polygon when its exterior ring does.</summary>
    private static GeoPolygon? SimplifyPolygon(GeoPolygon polygon, double tolerance, CancellationToken cancellationToken)
    {
        var rings = new List<GeoPosition[]>(polygon.Rings.Count);
        for (var i = 0; i < polygon.Rings.Count; i++)
        {
            var ring = SimplifyRing(polygon.Rings[i], tolerance, cancellationToken);
            if (ring is null)
            {
                if (i == 0)
                    return null;

                continue;
            }

            rings.Add(ring);
        }

        return new GeoPolygon(rings);
    }

    /// <summary>Simplifies a ring, cut at its first position and at the position that is the furthest from it, so that its two halves are simplified as lines.</summary>
    private static GeoPosition[]? SimplifyRing(IReadOnlyList<GeoPosition> ring, double tolerance, CancellationToken cancellationToken)
    {
        var count = IsClosed(ring) ? ring.Count - 1 : ring.Count;
        if (count < 3)
            return null;

        var furthest = 0;
        var distance = -1.0;
        for (var i = 1; i < count; i++)
        {
            var d = SquaredDistance(ring[0], ring[i]);
            if (d > distance)
            {
                distance = d;
                furthest = i;
            }
        }

        var first = SimplifyLine([.. ring.Take(furthest + 1)], tolerance, cancellationToken);
        var second = SimplifyLine([.. ring.Skip(furthest).Take(count - furthest), ring[0]], tolerance, cancellationToken);

        // Three distinct positions, closed by the first one
        var result = new List<GeoPosition>(first.Count + second.Count);
        result.AddRange(first);
        result.AddRange(second.Skip(1));
        return result.Count < 4 ? null : [.. result];
    }

    /// <summary>The Douglas–Peucker algorithm: keeps the ends, and the positions that are further than the tolerance from the segment between the positions that are kept around them.</summary>
    private static List<GeoPosition> SimplifyLine(IReadOnlyList<GeoPosition> positions, double tolerance, CancellationToken cancellationToken)
    {
        var deduplicated = RemoveDuplicates(positions);
        if (deduplicated.Length <= 2)
            return [.. deduplicated];

        var keep = new bool[deduplicated.Length];
        keep[0] = true;
        keep[^1] = true;
        var squaredTolerance = tolerance * tolerance;

        // Most lines are cut in parts of similar lengths, and each position is compared a few times. When the parts are not,
        // as for a zigzag whose positions are kept one by one, the furthest positions are searched in a tree.
        FurthestPositionFinder? finder = null;
        var comparisons = 0L;
        var maxComparisons = (long)MaxComparisonsPerPosition * deduplicated.Length;
        var stack = new Stack<(int Start, int End)>();
        stack.Push((0, deduplicated.Length - 1));
        while (stack.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (start, end) = stack.Pop();
            if (finder is null && comparisons > maxComparisons)
            {
                if (HasUsualCoordinates(deduplicated))
                {
                    finder = new FurthestPositionFinder(deduplicated);
                }
                else
                {
                    maxComparisons = long.MaxValue;
                }
            }

            int index;
            if (finder is not null && end - start > FurthestPositionFinder.LeafLength)
            {
                index = finder.Find(start, end, squaredTolerance);
            }
            else
            {
                index = FindFurthest(deduplicated, start, end, squaredTolerance);
                comparisons += end - start;
            }

            if (index < 0)
                continue;

            keep[index] = true;
            stack.Push((start, index));
            stack.Push((index, end));
        }

        var result = new List<GeoPosition>();
        for (var i = 0; i < deduplicated.Length; i++)
        {
            if (keep[i])
            {
                result.Add(deduplicated[i]);
            }
        }

        return result;
    }

    /// <summary>Finds the first of the positions that are the furthest from the segment between two positions of a line, among the ones between them, or -1 when none is further than the tolerance.</summary>
    private static int FindFurthest(GeoPosition[] positions, int start, int end, double squaredTolerance)
    {
        var index = -1;
        var max = squaredTolerance;
        for (var i = start + 1; i < end; i++)
        {
            var distance = SquaredDistanceToSegment(positions[i], positions[start], positions[end]);
            if (distance > max)
            {
                max = distance;
                index = i;
            }
        }

        return index;
    }

    /// <summary>Gets a value indicating whether the squares of the coordinates of a line can be computed with their usual precision: the lines are not on the grid of the combiner, and can have any coordinates.</summary>
    private static bool HasUsualCoordinates(GeoPosition[] positions)
    {
        var max = 0.0;
        foreach (ref readonly var position in positions.AsSpan())
        {
            max = Math.Max(max, Math.Max(Math.Abs(position.Longitude), Math.Abs(position.Latitude)));
        }

        return max is >= 1 / FurthestPositionFinder.MaxCoordinate and <= FurthestPositionFinder.MaxCoordinate;
    }

    /// <summary>Cuts lines to a box: the pieces that are inside the box, and the positions where the lines only touch it.</summary>
    private static GeoGeometry? ClipLines(GeoLineString[] lines, GeoBounds bounds, bool asMultiLineString)
    {
        var pieces = new List<GeoPosition[]>();
        var contacts = new List<GeoPosition>();
        foreach (var line in lines)
        {
            ClipLine(line.PositionArray, bounds, pieces, contacts);
        }

        var lineGeometry = ToLineGeometry(pieces, asMultiLineString);
        if (contacts.Count == 0)
            return lineGeometry;

        // A contact that is a vertex of a piece, such as the first position of a closed line, is already in the result
        var seen = new HashSet<(double Longitude, double Latitude)>(pieces.SelectMany(piece => piece).Select(position => (position.Longitude, position.Latitude)));
        var points = contacts.Where(position => seen.Add((position.Longitude, position.Latitude))).ToArray();
        GeoGeometry? pointGeometry = points.Length switch
        {
            0 => null,
            1 => new GeoPoint(points[0]),
            _ => new GeoMultiPoint(points),
        };

        if (pointGeometry is null)
            return lineGeometry;

        return lineGeometry is null ? pointGeometry : new GeoGeometryCollection([lineGeometry, pointGeometry]);
    }

    /// <summary>Cuts a line to a box with the Liang–Barsky algorithm: the pieces that are inside the box, in order, and the positions where the line only touches it.</summary>
    private static void ClipLine(GeoPosition[] positions, GeoBounds bounds, List<GeoPosition[]> pieces, List<GeoPosition> contacts)
    {
        var current = new List<GeoPosition>();
        if (positions.Length == 1)
        {
            if (IsInside(bounds, positions[0]))
            {
                pieces.Add([positions[0]]);
            }

            return;
        }

        for (var i = 0; i + 1 < positions.Length; i++)
        {
            var a = positions[i];
            var b = positions[i + 1];
            if (!TryClipSegment(a, b, bounds, out var t0, out var t1))
            {
                Flush();
                continue;
            }

            var start = GetPosition(a, b, t0);
            var end = GetPosition(a, b, t1);
            if (current.Count == 0 || !IsSameLocation(current[^1], start))
            {
                Flush();
                current.Add(start);
            }

            // Otherwise, the segment only touches the box, or repeats a position
            if (!IsSameLocation(start, end))
            {
                current.Add(end);
            }

            if (t1 < 1)
            {
                Flush();
            }
        }

        Flush();

        void Flush()
        {
            if (current.Count >= 2)
            {
                pieces.Add([.. current]);
            }
            else if (current.Count == 1)
            {
                contacts.Add(current[0]);
            }

            current.Clear();
        }

        // The ends are exact, so that a piece starts where the previous one ends. The positions between them are on a side of
        // the box: they get its exact coordinate, and the rounding of the other one cannot move them out of the box.
        GeoPosition GetPosition(GeoPosition a, GeoPosition b, double t)
        {
            var position = t switch
            {
                0 => a,
                1 => b,
                _ => Interpolate(a, b, t),
            };

            if (t is > 0 and < 1)
            {
                position = position with
                {
                    Longitude = t == GetSideRatio(a.Longitude, b.Longitude, bounds.West) ? bounds.West : t == GetSideRatio(a.Longitude, b.Longitude, bounds.East) ? bounds.East : position.Longitude,
                    Latitude = t == GetSideRatio(a.Latitude, b.Latitude, bounds.South) ? bounds.South : t == GetSideRatio(a.Latitude, b.Latitude, bounds.North) ? bounds.North : position.Latitude,
                };
            }

            return IsInside(bounds, position) ? position : position with { Longitude = Math.Clamp(position.Longitude, bounds.West, bounds.East), Latitude = Math.Clamp(position.Latitude, bounds.South, bounds.North) };
        }

        // Where a segment reaches a side, computed as TryClipSegment does
        static double GetSideRatio(double start, double end, double side) => (side - start) / (end - start);
    }

    private static bool TryClipSegment(GeoPosition a, GeoPosition b, GeoBounds bounds, out double t0, out double t1)
    {
        t0 = 0;
        t1 = 1;
        var dx = b.Longitude - a.Longitude;
        var dy = b.Latitude - a.Latitude;
        return Clip(-dx, a.Longitude - bounds.West, ref t0, ref t1)
            && Clip(dx, bounds.East - a.Longitude, ref t0, ref t1)
            && Clip(-dy, a.Latitude - bounds.South, ref t0, ref t1)
            && Clip(dy, bounds.North - a.Latitude, ref t0, ref t1);

        static bool Clip(double p, double q, ref double t0, ref double t1)
        {
            if (p == 0)
                return q >= 0;

            var t = q / p;
            if (p < 0)
            {
                if (t > t1)
                    return false;

                if (t > t0)
                {
                    t0 = t;
                }
            }
            else
            {
                if (t < t0)
                    return false;

                if (t < t1)
                {
                    t1 = t;
                }
            }

            return true;
        }
    }

    private static GeoPosition Interpolate(GeoPosition a, GeoPosition b, double t)
    {
        double? altitude = a.Altitude is { } altitudeA && b.Altitude is { } altitudeB ? altitudeA + ((altitudeB - altitudeA) * t) : null;
        double? measure = a.Measure is { } measureA && b.Measure is { } measureB ? measureA + ((measureB - measureA) * t) : null;
        DateTimeOffset? time = a.Time is { } timeA && b.Time is { } timeB ? timeA + ((timeB - timeA) * t) : null;
        return new GeoPosition(a.Longitude + ((b.Longitude - a.Longitude) * t), a.Latitude + ((b.Latitude - a.Latitude) * t), altitude) { Measure = measure, Time = time };
    }

    private static GeoGeometry? ToLineGeometry(List<GeoPosition[]> pieces, bool asMultiLineString)
    {
        if (pieces.Count == 0)
            return null;

        if (pieces.Count == 1 && !asMultiLineString)
            return new GeoLineString(pieces[0]);

        return new GeoMultiLineString(pieces.Select(piece => new GeoLineString(piece)));
    }

    /// <summary>Repairs a polygon: the area its rings fill with the even-odd rule.</summary>
    private static List<(long X, long Y)[]> RepairPolygon(GeoPolygon polygon, CancellationToken cancellationToken) => PolygonCombiner.Combine(polygon.Rings, second: null, PolygonCombineMode.Union, PolygonFillRule.EvenOdd, PolygonFillRule.EvenOdd, cancellationToken);

    /// <summary>Repairs a multi-polygon: the union of the areas its polygons fill, each one with the even-odd rule.</summary>
    private static List<(long X, long Y)[]> RepairMultiPolygon(IReadOnlyList<GeoPolygon> polygons, CancellationToken cancellationToken)
    {
        var parts = polygons.Select(polygon => RepairPolygon(polygon, cancellationToken)).Where(contours => contours.Count != 0).ToList();
        if (parts.Count <= 1)
            return parts.Count == 0 ? [] : parts[0];

        // The contours of the repaired polygons are oriented: the counter-clockwise rule unites them
        var rings = parts.SelectMany(contours => contours).Select(contour => (IReadOnlyList<GeoPosition>)Array.ConvertAll(contour, PolygonCombiner.ToPosition));
        return PolygonCombiner.Combine(rings, second: null, PolygonCombineMode.Union, PolygonFillRule.CounterClockwise, PolygonFillRule.CounterClockwise, cancellationToken);
    }

    /// <summary>Gets the rings of the polygons of a geometry, the exterior rings counter-clockwise and the holes clockwise.</summary>
    internal static IEnumerable<IReadOnlyList<GeoPosition>> GetOrientedRings(GeoGeometry geometry)
    {
        foreach (var simple in geometry.GetSimpleGeometries())
        {
            if (simple is not GeoPolygon polygon)
                continue;

            for (var i = 0; i < polygon.Rings.Count; i++)
            {
                var ring = polygon.Rings[i];
                var isCounterClockwise = GetDoubledGridArea(ring) > 0;
                yield return isCounterClockwise == (i == 0) ? ring : [.. ring.Reverse()];
            }
        }
    }

    private static bool IsPolygonal(GeoGeometry geometry) => geometry.GetSimpleGeometries().All(simple => simple is GeoPolygon);

    /// <summary>Builds polygons from contours: each counter-clockwise contour is an exterior ring, and each clockwise one a hole of the smallest exterior ring around it.</summary>
    internal static GeoGeometry ToGeometry(List<(long X, long Y)[]> contours, bool asMultiPolygon, CancellationToken cancellationToken)
    {
        var shells = new List<(long X, long Y)[]>();
        var holes = new List<(long X, long Y)[]>();
        foreach (var contour in contours)
        {
            if (contour.Length < 3)
                continue;

            if (GetDoubledArea(contour) > 0)
            {
                shells.Add(contour);
            }
            else
            {
                holes.Add(contour);
            }
        }

        var shellIndex = new ContourIndex(shells, [.. shells.Select(GetDoubledArea)]);
        var shellHoles = shells.ConvertAll(_ => new List<(long X, long Y)[]>());
        foreach (var hole in holes)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // The middle of an edge of the hole is on no other contour: the contours only meet at vertices
            var best = shellIndex.FindSmallest(hole[0].X + hole[1].X, hole[0].Y + hole[1].Y);
            if (best >= 0)
            {
                shellHoles[best].Add(hole);
            }
        }

        var polygons = new GeoPolygon[shells.Count];
        for (var i = 0; i < shells.Count; i++)
        {
            polygons[i] = GeoPolygon.FromOwnedArrays([ToRing(shells[i]), .. shellHoles[i].Select(ToRing)]);
        }

        if (polygons.Length == 1 && !asMultiPolygon)
            return polygons[0];

        if (polygons.Length == 0 && !asMultiPolygon)
            return new GeoPolygon([]);

        return new GeoMultiPolygon(polygons);

        static GeoPosition[] ToRing((long X, long Y)[] contour)
        {
            var ring = new GeoPosition[contour.Length + 1];
            for (var i = 0; i < contour.Length; i++)
            {
                ring[i] = PolygonCombiner.ToPosition(contour[i]);
            }

            ring[^1] = ring[0];
            return ring;
        }
    }

    private static Int128 GetDoubledArea((long X, long Y)[] contour)
    {
        Int128 area = 0;
        for (var i = 0; i < contour.Length; i++)
        {
            var a = contour[i];
            var b = contour[(i + 1) % contour.Length];
            area += ((Int128)a.X * b.Y) - ((Int128)b.X * a.Y);
        }

        return area;
    }

    /// <summary>Gets twice the signed area of a ring moved to the grid of the combiner, exactly: the rounding errors of an area in degrees can change the sign of the one of a small ring.</summary>
    internal static Int128 GetDoubledGridArea(IReadOnlyList<GeoPosition> ring)
    {
        Int128 area = 0;
        if (ring.Count == 0)
            return area;

        var (x, y) = ToGrid(ring[^1]);
        for (var i = 0; i < ring.Count; i++)
        {
            var (nextX, nextY) = ToGrid(ring[i]);
            area += ((Int128)x * nextY) - ((Int128)nextX * y);
            (x, y) = (nextX, nextY);
        }

        return area;

        static (long X, long Y) ToGrid(GeoPosition position) => (PolygonCombiner.ToGrid(position.Longitude), PolygonCombiner.ToGrid(position.Latitude));
    }

    private static GeoPosition[] RemoveDuplicates(IReadOnlyList<GeoPosition> positions)
    {
        var result = new List<GeoPosition>(positions.Count);
        foreach (var position in positions)
        {
            if (result.Count == 0 || !IsSameLocation(result[^1], position))
            {
                result.Add(position);
            }
        }

        return [.. result];
    }

    // The measures and the times are not compared: a GPS that does not move records the same location at different times
    private static bool IsSameLocation(GeoPosition a, GeoPosition b) => a.Longitude.Equals(b.Longitude) && a.Latitude.Equals(b.Latitude) && a.Altitude.Equals(b.Altitude);

    private static bool IsClosed(IReadOnlyList<GeoPosition> ring) => ring.Count > 1 && ring[0].Longitude == ring[^1].Longitude && ring[0].Latitude == ring[^1].Latitude;

    // On the longitudes as they are, as for the lines and the polygons: unlike GeoBounds.Contains, 180 and -180 are two sides of the map
    private static bool IsInside(GeoBounds bounds, GeoPosition position) => position.Longitude >= bounds.West && position.Longitude <= bounds.East && position.Latitude >= bounds.South && position.Latitude <= bounds.North;

    private static bool Contains(GeoBounds outer, GeoBounds inner) => inner.West >= outer.West && inner.East <= outer.East && inner.South >= outer.South && inner.North <= outer.North;

    private static bool Intersects(GeoBounds a, GeoBounds b) => b.West <= a.East && b.East >= a.West && b.South <= a.North && b.North >= a.South;

    private static double SquaredDistance(GeoPosition a, GeoPosition b)
    {
        var dx = b.Longitude - a.Longitude;
        var dy = b.Latitude - a.Latitude;
        return (dx * dx) + (dy * dy);
    }

    internal static double SquaredDistanceToSegment(in GeoPosition point, in GeoPosition a, in GeoPosition b)
    {
        var dx = b.Longitude - a.Longitude;
        var dy = b.Latitude - a.Latitude;
        var lengthSquared = (dx * dx) + (dy * dy);
        if (lengthSquared == 0)
            return SquaredDistance(point, a);

        var t = Math.Clamp((((point.Longitude - a.Longitude) * dx) + ((point.Latitude - a.Latitude) * dy)) / lengthSquared, 0, 1);
        var x = a.Longitude + (t * dx) - point.Longitude;
        var y = a.Latitude + (t * dy) - point.Latitude;
        return (x * x) + (y * y);
    }
}
