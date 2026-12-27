using System.Runtime.InteropServices;

namespace Meziantou.Framework.Geo.Internals;

/// <summary>The geometries that cross the 180th meridian: detection, split, clip to a box that crosses it, and labels.</summary>
internal static class AntimeridianOperations
{
    /// <summary>
    /// Gets a value that indicates whether an edge is meant to cross the 180th meridian: its ends are more than 180° of
    /// longitude apart, and they are not both on the 180th meridian, as the edges of a box around the whole world are.
    /// </summary>
    public static bool IsCrossingEdge(GeoPosition a, GeoPosition b) => Math.Abs(b.Longitude - a.Longitude) > 180 && !(Math.Abs(a.Longitude) == 180 && Math.Abs(b.Longitude) == 180);

    public static bool CrossesAntimeridian(GeoGeometry geometry) => geometry.GetSimpleGeometries().Any(simple => simple switch
    {
        GeoLineString lineString => HasCrossingEdge(lineString.Positions, closed: false),
        GeoPolygon polygon => polygon.Rings.Any(ring => HasCrossingEdge(ring, closed: true)),
        _ => false,
    });

    public static GeoGeometry Split(GeoGeometry geometry, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        switch (geometry)
        {
            case GeoPoint point:
                return IsInRange(point.Position) ? point : new GeoPoint(Normalize(point.Position));

            case GeoMultiPoint multiPoint:
                return multiPoint.Positions.All(IsInRange) ? multiPoint : new GeoMultiPoint(multiPoint.Positions.Select(Normalize));

            case GeoLineString lineString:
                if (!NeedsSplit(lineString.Positions, closed: false))
                    return lineString;

                var pieces = SplitLine(lineString.Positions);
                return pieces.Count == 1 ? new GeoLineString(pieces[0]) : new GeoMultiLineString(pieces.Select(piece => new GeoLineString(piece)));

            case GeoMultiLineString multiLineString:
                if (!multiLineString.LineStrings.Any(lineString => NeedsSplit(lineString.Positions, closed: false)))
                    return multiLineString;

                return new GeoMultiLineString(multiLineString.LineStrings.SelectMany(lineString => SplitLine(lineString.Positions)).Select(piece => new GeoLineString(piece)));

            case GeoPolygon polygon:
                if (!NeedsSplit(polygon))
                    return polygon;

                var polygons = SplitPolygon(polygon, cancellationToken);
                return polygons.Count == 1 ? polygons[0] : new GeoMultiPolygon(polygons);

            case GeoMultiPolygon multiPolygon:
                if (!multiPolygon.Polygons.Any(NeedsSplit))
                    return multiPolygon;

                return new GeoMultiPolygon(multiPolygon.Polygons.SelectMany(polygon => NeedsSplit(polygon) ? SplitPolygon(polygon, cancellationToken) : (IEnumerable<GeoPolygon>)[polygon]));

            case GeoGeometryCollection collection:
                var parts = collection.Geometries.Select(part => Split(part, cancellationToken)).ToArray();
                return parts.SequenceEqual(collection.Geometries) ? collection : new GeoGeometryCollection(parts);

            default:
                return geometry;
        }
    }

    /// <summary>Cuts a geometry to a box that crosses the 180th meridian: the part east of its west side, and the part west of its east side.</summary>
    public static GeoGeometry? ClipWrapped(GeoGeometry geometry, GeoBounds bounds, CancellationToken cancellationToken)
    {
        var east = GeoOperations.Clip(geometry, bounds with { East = 180 }, cancellationToken);
        var west = GeoOperations.Clip(geometry, bounds with { West = -180 }, cancellationToken);
        if (east is null)
            return west;

        if (west is null)
            return east;

        GeoGeometry[] simples = [.. east.GetSimpleGeometries(), .. west.GetSimpleGeometries()];
        if (simples.All(simple => simple is GeoPoint))
            return new GeoMultiPoint(simples.Select(simple => ((GeoPoint)simple).Position));

        if (simples.All(simple => simple is GeoLineString))
            return new GeoMultiLineString(simples.Cast<GeoLineString>());

        if (simples.All(simple => simple is GeoPolygon))
            return new GeoMultiPolygon(simples.Cast<GeoPolygon>());

        return new GeoGeometryCollection([east, west]);
    }

    /// <summary>
    /// Gets the signed area of a ring in square degrees, or a number that only has the sign of the area when the ring goes
    /// around a pole: positive when the area is on the left of the ring, which turns counterclockwise seen from above.
    /// </summary>
    public static double GetSignedArea(IReadOnlyList<GeoPosition> ring)
    {
        if (!HasCrossingEdge(ring, closed: true))
            return ShapefileRings.GetSignedArea(ring);

        // Eastward, the North Pole is on the left
        var unwrapped = GetUnwrappedPositions(ring);
        var turn = GetTurnAroundPole(unwrapped);
        return turn == 0 ? ShapefileRings.GetSignedArea(ToPositions(unwrapped)) : turn * GetNearestPole(ring);
    }

    /// <summary>
    /// Gets the area of a ring in square degrees and its centroid, as on an equirectangular map. The ring can cross the 180th
    /// meridian, and is closed through the pole it goes around, if any. When it crosses itself, its parts can cancel each
    /// other and the centroid be anywhere: the mean of its positions is used instead when the centroid is out of its bounds.
    /// The result does not depend on the first position of the ring.
    /// </summary>
    public static (double Area, GeoPosition Centroid) GetAreaAndCentroid(IReadOnlyList<GeoPosition> ring)
    {
        // The centroid can be exactly on a side of the bounds, such as a pole: the rounding of the sums, which depends on
        // their order, would tell whether it is out of them
        ring = GetCanonicalRing(ring);
        var unwrapped = GetUnwrappedPositions(ring);
        if (GetTurnAroundPole(unwrapped) != 0)
            return GetPolarAreaAndCentroid(ring, unwrapped);

        var positions = ToPositions(unwrapped);
        var (area, centroid) = GeoPolygon.GetAreaAndCentroid(positions);
        var bounds = GeoBounds.FromPositions(positions)!.Value;
        if (!(centroid.Longitude >= bounds.West && centroid.Longitude <= bounds.East && centroid.Latitude >= bounds.South && centroid.Latitude <= bounds.North))
        {
            centroid = GetMean(ring);
        }

        return (Math.Abs(area), centroid with { Longitude = NormalizeLongitude(centroid.Longitude) });
    }

    /// <summary>
    /// Gets the positions of a ring from a position that only depends on their cyclic order: the one that starts the smallest
    /// sequence of positions. A repeated position, as the one that closes the ring, is there once.
    /// </summary>
    private static GeoPosition[] GetCanonicalRing(IReadOnlyList<GeoPosition> ring)
    {
        GeoPosition[] vertices = [.. ring.Where((position, i) => Compare(position, ring[i == 0 ? ring.Count - 1 : i - 1]) != 0)];
        if (vertices.Length == 0)
            return [ring[0]];

        // The smallest rotation of a sequence, in linear time: two candidates, and the length of their common start
        var (first, second, length) = (0, 1, 0);
        while (first < vertices.Length && second < vertices.Length && length < vertices.Length)
        {
            var comparison = Compare(vertices[(first + length) % vertices.Length], vertices[(second + length) % vertices.Length]);
            if (comparison == 0)
            {
                length++;
                continue;
            }

            // No position of the common start of the larger candidate starts a smaller sequence
            if (comparison > 0)
            {
                first += length + 1;
            }
            else
            {
                second += length + 1;
            }

            if (first == second)
            {
                second++;
            }

            length = 0;
        }

        var start = Math.Min(first, second);
        return [.. vertices.AsSpan(start), .. vertices.AsSpan(0, start)];

        static int Compare(GeoPosition a, GeoPosition b)
        {
            var comparison = a.Longitude.CompareTo(b.Longitude);
            return comparison != 0 ? comparison : a.Latitude.CompareTo(b.Latitude);
        }
    }

    // The sum of the areas between each edge and the pole, on a map from -180 to 180: only its rounding depends on the first position
    private static (double Area, GeoPosition Centroid) GetPolarAreaAndCentroid(IReadOnlyList<GeoPosition> ring, UnwrappedPosition[] unwrapped)
    {
        var pole = GetNearestPole(ring);
        var area = 0.0;
        var momentX = 0.0;
        var momentY = 0.0;
        var minLatitude = pole;
        var maxLatitude = pole;
        for (var i = 0; i < unwrapped.Length; i++)
        {
            var a = unwrapped[i];
            minLatitude = Math.Min(minLatitude, a.Latitude);
            maxLatitude = Math.Max(maxLatitude, a.Latitude);
            var b = unwrapped[(i + 1) % unwrapped.Length];
            var (startX, startY) = (a.Longitude, a.Latitude - pole);
            var (endX, endY) = (GetLongitudeAfter(a, b), b.Latitude - pole);

            // The meridian ±180 between the ends, if any, cuts the edge in two
            var meridian = GetMeridianAfter(Math.Min(startX, endX));
            if (meridian < Math.Max(startX, endX))
            {
                var y = startY + ((endY - startY) * (meridian - startX) / (endX - startX));
                Add(startX, startY, meridian, y);
                Add(meridian, y, endX, endY);
            }
            else
            {
                Add(startX, startY, endX, endY);
            }
        }

        var centroid = new GeoPosition(momentX / area, pole + (momentY / area));
        if (!(Math.Abs(centroid.Longitude) <= 180 && centroid.Latitude >= minLatitude && centroid.Latitude <= maxLatitude))
        {
            centroid = new GeoPosition(ring.Average(position => NormalizeLongitude(position.Longitude)), ring.Average(position => position.Latitude));
        }

        return (Math.Abs(area), centroid);

        void Add(double x0, double y0, double x1, double y1)
        {
            var offset = 360.0 * Math.Floor((((x0 + x1) / 2) + 180) / 360);
            x0 -= offset;
            x1 -= offset;
            var width = x1 - x0;
            area += width * (y0 + y1) / 2;
            momentX += width * ((x0 * ((2 * y0) + y1)) + (x1 * (y0 + (2 * y1)))) / 6;
            momentY += width * ((y0 * y0) + (y0 * y1) + (y1 * y1)) / 6;
        }
    }

    /// <summary>Gets the mean of positions, each one taken on the shortest way from the previous one, so that positions on both sides of the 180th meridian do not average to the other side of the world.</summary>
    public static GeoPosition GetMean(IReadOnlyList<GeoPosition> positions)
    {
        var offset = 0.0;
        var longitudes = 0.0;
        var latitudes = 0.0;
        for (var i = 0; i < positions.Count; i++)
        {
            var delta = i > 0 ? positions[i].Longitude - positions[i - 1].Longitude : 0;
            if (Math.Abs(delta) > 180)
            {
                offset -= 360 * Math.Round(delta / 360, MidpointRounding.AwayFromZero);
            }

            longitudes += positions[i].Longitude + offset;
            latitudes += positions[i].Latitude;
        }

        return new GeoPosition(NormalizeLongitude(longitudes / positions.Count), latitudes / positions.Count);
    }

    /// <summary>
    /// Gets the mean of points, which are not in a meaningful order: their longitudes are taken on the shortest arc that
    /// contains them all, so that points on both sides of the 180th meridian do not average to the other side of the world.
    /// </summary>
    public static GeoPosition GetUnorderedMean(List<GeoPosition> positions)
    {
        // Sorted, so that the rounding of the sums does not depend on the order of the points either
        var points = positions
            .Select(position => (Longitude: NormalizeLongitude(position.Longitude), position.Latitude))
            .Order()
            .ToArray();

        // The shortest arc is the complement of the largest gap. The gap around the 180th meridian wins ties, as in LongitudeRange.
        var bestGap = points[0].Longitude + 360 - points[^1].Longitude;
        var start = 0;
        for (var i = 1; i < points.Length; i++)
        {
            var gap = points[i].Longitude - points[i - 1].Longitude;
            if (gap > bestGap)
            {
                bestGap = gap;
                start = i;
            }
        }

        var longitudes = 0.0;
        var latitudes = 0.0;
        for (var i = 0; i < points.Length; i++)
        {
            longitudes += points[i].Longitude + (i < start ? 360 : 0);
            latitudes += points[i].Latitude;
        }

        return new GeoPosition(NormalizeLongitude(longitudes / points.Length), latitudes / points.Length);
    }

    public static double NormalizeLongitude(double longitude)
    {
        if (longitude is >= -180 and <= 180)
            return longitude;

        return longitude - (360 * Math.Floor((longitude + 180) / 360));
    }

    private static bool HasCrossingEdge(IReadOnlyList<GeoPosition> positions, bool closed)
    {
        for (var i = 1; i < positions.Count; i++)
        {
            if (IsCrossingEdge(positions[i - 1], positions[i]))
                return true;
        }

        return closed && positions.Count > 1 && IsCrossingEdge(positions[^1], positions[0]);
    }

    private static bool IsInRange(GeoPosition position) => position.Longitude is >= -180 and <= 180;

    private static GeoPosition Normalize(GeoPosition position) => IsInRange(position) ? position : position with { Longitude = NormalizeLongitude(position.Longitude) };

    private static bool NeedsSplit(IReadOnlyList<GeoPosition> positions, bool closed) => HasCrossingEdge(positions, closed) || !positions.All(IsInRange);

    private static bool NeedsSplit(GeoPolygon polygon) => polygon.Rings.Any(ring => NeedsSplit(ring, closed: true));

    private static GeoPosition[] ToPositions(UnwrappedPosition[] positions) => Array.ConvertAll(positions, position => position.Shift(0));

    /// <summary>Gets the longitude of the position at the end of an edge, on the way of the edge: it can be a number of turns away from the one of the position.</summary>
    private static double GetLongitudeAfter(UnwrappedPosition start, UnwrappedPosition end) => end.Original.Longitude + GetOffsetAfter(start, end.Original);

    private static double GetOffsetAfter(UnwrappedPosition start, GeoPosition end)
    {
        if (!IsCrossingEdge(start.Original, end))
            return start.Offset;

        return start.Offset - (360 * Math.Round((end.Longitude - start.Original.Longitude) / 360, MidpointRounding.AwayFromZero));
    }

    /// <summary>Gets the degrees of longitude between the start and the end of an unwrapped ring: 0, or whole turns for a ring that goes around a pole, such as the coast of Antarctica.</summary>
    private static double GetTurnAroundPole(UnwrappedPosition[] ring) => GetOffsetAfter(ring[^1], ring[0].Original);

    /// <summary>Gets the latitude of the pole a ring is nearest to.</summary>
    private static double GetNearestPole(IReadOnlyList<GeoPosition> ring) => SphericalGeometry.IsNearNorthPole(ring) ? 90 : -90;

    /// <summary>Gets the first meridian 180 + 360k after a longitude.</summary>
    private static double GetMeridianAfter(double longitude) => 180 + (360 * (Math.Floor((longitude - 180) / 360) + 1));

    /// <summary>Gets the positions with longitudes that take the shortest way at each edge that crosses the 180th meridian, so they go past ±180 instead of jumping.</summary>
    private static UnwrappedPosition[] GetUnwrappedPositions(IReadOnlyList<GeoPosition> positions)
    {
        var result = new UnwrappedPosition[positions.Count];
        var offset = 0.0;
        for (var i = 0; i < positions.Count; i++)
        {
            if (i > 0)
            {
                offset = GetOffsetAfter(result[i - 1], positions[i]);
            }

            result[i] = new UnwrappedPosition(positions[i], offset);
        }

        return result;
    }

    /// <summary>The window of longitudes [360k - 180, 360k + 180] that contains a longitude: 0 for [-180, 180).</summary>
    private static int GetWindow(double longitude) => (int)Math.Floor((longitude + 180) / 360);

    private static List<GeoPosition[]> SplitLine(IReadOnlyList<GeoPosition> positions)
    {
        if (positions.Count < 2)
            return [[.. positions.Select(Normalize)]];

        var unwrapped = GetUnwrappedPositions(positions);
        var pieces = new List<GeoPosition[]>();
        List<GeoPosition>? current = null;
        var currentWindow = 0;
        for (var i = 1; i < unwrapped.Length; i++)
        {
            var a = unwrapped[i - 1];
            var b = unwrapped[i];

            // The meridian ±180 strictly between the ends, if any: an unwrapped edge spans at most 180°, so it crosses at most one
            var low = Math.Min(a.Longitude, b.Longitude);
            var high = Math.Max(a.Longitude, b.Longitude);
            var meridian = 180 + (360 * Math.Ceiling((low - 180) / 360));
            if (meridian > low && meridian < high)
            {
                var t = (meridian - a.Longitude) / (b.Longitude - a.Longitude);
                var (originalA, originalB) = (a.Original, b.Original);
                var crossing = new UnwrappedPosition(
                    originalA with
                    {
                        Longitude = meridian,
                        Latitude = originalA.Latitude + (t * (originalB.Latitude - originalA.Latitude)),
                        Altitude = originalA.Altitude is { } altitudeA && originalB.Altitude is { } altitudeB ? altitudeA + (t * (altitudeB - altitudeA)) : null,
                        Measure = originalA.Measure is { } measureA && originalB.Measure is { } measureB ? measureA + (t * (measureB - measureA)) : null,
                        Time = originalA.Time is { } timeA && originalB.Time is { } timeB ? timeA + ((timeB - timeA) * t) : null,
                    },
                    Offset: 0);

                AddEdge(a, crossing);
                AddEdge(crossing, b);
            }
            else
            {
                AddEdge(a, b);
            }
        }

        pieces.Add([.. current!]);
        return pieces;

        void AddEdge(UnwrappedPosition a, UnwrappedPosition b)
        {
            var middle = (a.Longitude + b.Longitude) / 2;
            var window = GetWindow(middle);

            // An edge on a meridian ±180 stays in the window of the previous edge; the first one keeps its longitude
            if (IsOnWindowSide(middle))
            {
                if (current is not null && Math.Abs(middle - (360.0 * currentWindow)) == 180)
                {
                    window = currentWindow;
                }
                else if (middle is not -180)
                {
                    window--;
                }
            }

            if (current is null)
            {
                current = [a.Shift(window)];
            }
            else if (window != currentWindow)
            {
                pieces.Add([.. current]);
                current = [a.Shift(window)];
            }

            current.Add(b.Shift(window));
            currentWindow = window;
        }

        static bool IsOnWindowSide(double longitude) => Math.IEEERemainder(longitude - 180, 360) == 0;
    }

    private static List<GeoPolygon> SplitPolygon(GeoPolygon polygon, CancellationToken cancellationToken)
    {
        if (polygon.Rings.Count == 0 || polygon.Rings[0].Count == 0)
            return [polygon];

        var exteriorPositions = GetUnwrappedPositions(polygon.Rings[0]);
        if (GetTurnAroundPole(exteriorPositions) != 0)
            return SplitPolarPolygon(polygon, cancellationToken);

        // Unwrap the rings: their longitudes may go past ±180. Each hole moves by turns of 360° next to the exterior ring.
        var exterior = ToPositions(exteriorPositions);
        var exteriorWest = exterior.Min(position => position.Longitude);
        var rings = new List<IReadOnlyList<GeoPosition>> { exterior };
        foreach (var hole in polygon.Rings.Skip(1))
        {
            if (hole.Count == 0)
                continue;

            var unwrapped = ToPositions(GetUnwrappedPositions(hole));
            var turns = Math.Floor((unwrapped[0].Longitude - exteriorWest) / 360);
            rings.Add(turns == 0 ? unwrapped : [.. unwrapped.Select(position => position with { Longitude = position.Longitude - (360 * turns) })]);
        }

        var unwrappedPolygon = new GeoPolygon(rings);
        var bounds = unwrappedPolygon.GetBounds()!.Value;
        var south = Math.Min(-90, bounds.South);
        var north = Math.Max(90, bounds.North);

        // Cut the polygon to each window of 360° it covers, and move each part back to [-180, 180]
        var result = new List<GeoPolygon>();
        for (var window = GetWindow(bounds.West); window <= (int)Math.Ceiling((bounds.East - 180) / 360); window++)
        {
            var part = GeoOperations.Clip(unwrappedPolygon, new GeoBounds((360.0 * window) - 180, south, (360.0 * window) + 180, north), cancellationToken);
            if (part is null)
                continue;

            if (window != 0)
            {
                // The parts are on the grid of the polygon operations: move them on the grid, so they stay exactly on it
                var shift = (long)(360 * window * PolygonCombiner.GridScale);
                part = part.Transform(position => position with { Longitude = (PolygonCombiner.ToGrid(position.Longitude) - shift) / PolygonCombiner.GridScale });
            }

            result.AddRange(part.GetSimpleGeometries().Cast<GeoPolygon>().Select(CutLongEdges));
        }

        return result.Count == 0 ? [NormalizePolygon(polygon)] : result;
    }

    private static GeoPolygon NormalizePolygon(GeoPolygon polygon) => new(polygon.Rings.Select(ring => ring.Select(Normalize)));

    /// <summary>
    /// Cuts a polygon that goes around a pole along the 180th meridian: the result goes from -180 to 180, and is closed
    /// through the pole there.
    /// </summary>
    private static List<GeoPolygon> SplitPolarPolygon(GeoPolygon polygon, CancellationToken cancellationToken)
    {
        GeoOperations.ValidateCoordinates(polygon, paramName: null);
        var pole = GetNearestPole(polygon.Rings[0]);
        var south = Math.Min(-90, polygon.GetPositions().Min(position => position.Latitude));
        var north = Math.Max(90, polygon.GetPositions().Max(position => position.Latitude));
        GeoPosition[] map = [new(-180, south), new(180, south), new(180, north), new(-180, north)];

        // Each ring is cut on its own: it can be there several times, and a position in an even number of them is outside
        var parts = polygon.Rings.Where(ring => ring.Count > 0)
            .Select(ring => PolygonCombiner.Combine(GetRingsAcrossMap(ring), [map], PolygonCombineMode.Intersect, PolygonFillRule.EvenOdd, PolygonFillRule.CounterClockwise, cancellationToken))
            .ToList();
        var contours = parts[0];
        if (contours.Count > 0 && parts.Count > 1)
        {
            contours = PolygonCombiner.Combine(ToRings(contours), parts.Skip(1).SelectMany(ToRings), PolygonCombineMode.Exclude, PolygonFillRule.CounterClockwise, PolygonFillRule.CounterClockwise, cancellationToken);
        }

        return contours.Count == 0 ? [NormalizePolygon(polygon)] : [.. GeoOperations.ToGeometry(contours, asMultiPolygon: false, cancellationToken).GetSimpleGeometries().Cast<GeoPolygon>().Select(CutLongEdges)];

        static IEnumerable<IReadOnlyList<GeoPosition>> ToRings(List<(long X, long Y)[]> contours) => contours.Select(contour => Array.ConvertAll(contour, PolygonCombiner.ToPosition));

        // The rings go on past ±180, so that the cut does not depend on their first position
        IEnumerable<IReadOnlyList<GeoPosition>> GetRingsAcrossMap(IReadOnlyList<GeoPosition> ring)
        {
            var unwrapped = GetUnwrappedPositions(ring);
            var west = unwrapped.Min(position => position.Longitude);
            var east = unwrapped.Max(position => position.Longitude);
            var turn = GetTurnAroundPole(unwrapped);
            if (turn == 0)
            {
                // A hole can be on both sides of the meridian
                for (var window = (int)Math.Floor((west + 180) / 360); window <= (int)Math.Ceiling((east - 180) / 360); window++)
                {
                    yield return Array.ConvertAll(unwrapped, position => position.Shift(window));
                }

                yield break;
            }

            // A ring that crosses itself can go around the pole several times: each of its turns is on the map
            var turnCount = (int)Math.Abs(turn / 360);
            for (var i = 0; i < turnCount; i++)
            {
                var offset = 360 * i;
                yield return RepeatAroundPole(Array.ConvertAll(unwrapped, position => position with { Offset = position.Offset + offset }), west + offset, east + offset, turn, pole);
            }
        }
    }

    /// <summary>
    /// Adds a position in the middle of the edges that are longer than 180° of longitude, which would be read as edges that
    /// cross the 180th meridian. The polygon combiner makes them, from edges that follow each other on a parallel.
    /// </summary>
    private static GeoPolygon CutLongEdges(GeoPolygon polygon)
    {
        if (!polygon.Rings.Any(ring => HasCrossingEdge(ring, closed: true)))
            return polygon;

        return new GeoPolygon(polygon.Rings.Select(ring => ring.SelectMany((position, i) =>
        {
            if (i == 0 || !IsCrossingEdge(ring[i - 1], position))
                return (GeoPosition[])[position];

            var previous = ring[i - 1];
            return [new GeoPosition((previous.Longitude + position.Longitude) / 2, (previous.Latitude + position.Latitude) / 2), position];
        })));
    }

    /// <summary>
    /// Gets a ring that goes around a pole as many times as it takes to cover the longitudes from -180 to 180, wherever it
    /// starts, then comes back through the pole. The ends are outside of these longitudes.
    /// </summary>
    private static GeoPosition[] RepeatAroundPole(UnwrappedPosition[] ring, double west, double east, double turn, double pole)
    {
        // Eastward, so that the first turn is the western one
        if (turn < 0)
        {
            ring = (UnwrappedPosition[])ring.Clone();
            Array.Reverse(ring);
            turn = -turn;
        }

        var firstTurn = (int)Math.Floor((-180 - east) / turn);
        var endTurn = (int)Math.Ceiling((180 - west) / turn);
        var result = new List<GeoPosition>((ring.Length * (endTurn - firstTurn)) + 3);
        for (var i = firstTurn; i < endTurn; i++)
        {
            foreach (var position in ring)
            {
                result.Add(Move(position, i));
            }
        }

        var end = Move(ring[0], endTurn);
        result.Add(end);
        result.Add(new GeoPosition(end.Longitude, pole));
        result.Add(new GeoPosition(result[0].Longitude, pole));
        return [.. result];

        GeoPosition Move(UnwrappedPosition position, int turns) => new UnwrappedPosition(position.Original, position.Offset + (turn * turns)).Shift(0);
    }

    /// <summary>A position whose longitude goes past ±180 by a number of turns: the original position is kept, so it comes back exactly when the turns are undone.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct UnwrappedPosition(GeoPosition Original, double Offset)
    {
        public double Longitude => Original.Longitude + Offset;

        public double Latitude => Original.Latitude;

        /// <summary>Gets the position moved to a window of longitudes.</summary>
        public GeoPosition Shift(int window)
        {
            var offset = Offset - (360.0 * window);
            return offset == 0 ? Original : Original with { Longitude = Original.Longitude + offset };
        }
    }
}
