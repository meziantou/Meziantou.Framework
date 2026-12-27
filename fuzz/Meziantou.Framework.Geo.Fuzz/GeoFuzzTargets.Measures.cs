using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Geo.Internals;

namespace Meziantou.Framework.Geo.Fuzz;

public static partial class GeoFuzzTargets
{
    // Two positions farther than this are nearly antipodal: their distance is approximate
    private const double MaxExactDistance = 19_000_000;

    private static readonly double[] MeasureScales = [1, 0.1, 0.01, 0.0001];

    /// <summary>
    /// <c>scale, distance, positions</c>: two lines, with <c>0xFE</c> between them, around 10° east and 45° north for the small
    /// scales. The distance between the lines is the shortest one between a vertex of one and an edge of the other, unless
    /// they cross, and does not depend on their order. The buffer of a line contains its vertices, and no vertex of the
    /// buffer is nearer than its distance.
    /// </summary>
    [FuzzTarget("geo-distance", MaxLength = 256)]
    [FuzzSeedSource(nameof(GetDistanceSeeds))]
    internal static void DistanceTarget(byte scaleIndex, byte distanceByte, ReadOnlySpan<byte> data)
    {
        var scale = FuzzReader.Pick(MeasureScales, scaleIndex);
        var (firstRings, secondRings) = ReadPolygons(data, scale: 1);
        var first = ToLine(firstRings);
        var second = ToLine(secondRings);
        if (first is null)
            return;

        if (second is not null)
        {
            var distance = first.Distance(second)!.Value;
            var reversed = second.Distance(first)!.Value;
            var expected = Math.Min(GetVertexDistance(first, second), GetVertexDistance(second, first));
            FuzzAssert.True(distance <= expected + 1e-4, $"The distance {Format(distance)} is not the shortest one, {Format(expected)}: {Describe(first)} and {Describe(second)}");
            if (expected < MaxExactDistance)
            {
                FuzzAssert.True(distance == 0 || Math.Abs(distance - expected) <= 1e-4, $"The distance {Format(distance)} is shorter than {Format(expected)}: {Describe(first)} and {Describe(second)}");
                var indexed = GeoDistance.GetDistance(first, second, maxOperationsPerItem: 0, CancellationToken.None)!.Value;
                FuzzAssert.True(Math.Abs(distance - indexed) <= 1e-4, $"The distance {Format(distance)} is {Format(indexed)} with the trees of long edges: {Describe(first)} and {Describe(second)}");
                FuzzAssert.True(Math.Abs(distance - reversed) <= 1e-4, $"The distance {Format(distance)} is {Format(reversed)} in the other order: {Describe(first)} and {Describe(second)}");
            }
        }

        // From 100 m to 25 km, far from the poles and from the 180th meridian
        if (first.Positions.Any(position => Math.Abs(position.Latitude) > 80 || Math.Abs(position.Longitude) > 170))
            return;

        var radius = 100.0 * (1 + distanceByte);
        var buffer = first.Buffer(radius);
        FuzzAssert.True(buffer is GeoPolygon or GeoMultiPolygon, "The buffer of a line is not made of polygons");
        AssertSimpleRings(buffer);
        foreach (var position in first.Positions)
        {
            FuzzAssert.True(ContainsPosition(buffer!, position), $"The buffer of {Format(radius)} m does not contain the position {Describe(position)} of {Describe(first)}");
        }

        // The edges of the buffer are straight in degrees, and cut the corners between two circles
        foreach (var position in buffer!.GetPositions().Take(50))
        {
            var distance = first.Distance(new GeoPoint(position))!.Value;
            FuzzAssert.True(Math.Abs(distance - radius) <= (radius * 0.02) + 0.1, $"The position {Describe(position)} of the buffer of {Format(radius)} m is at {Format(distance)} m of {Describe(first)}");
        }

        GeoLineString? ToLine(List<GeoPosition[]> rings)
        {
            var origin = scale == 1 ? default : new GeoPosition(10, 45);
            GeoPosition[] positions = [.. rings.SelectMany(ring => ring).Select(position => new GeoPosition(origin.Longitude + (position.Longitude * scale), Math.Clamp(origin.Latitude + (position.Latitude * scale), -90, 90)))];
            return positions.Length is 0 ? null : new GeoLineString(positions.Length is 1 ? [positions[0], positions[0]] : positions);
        }

        static double GetVertexDistance(GeoLineString vertices, GeoLineString edges)
        {
            var result = double.PositiveInfinity;
            foreach (var vertex in vertices.Positions)
            {
                for (var i = 1; i < edges.Positions.Count; i++)
                {
                    result = Math.Min(result, new GeoPoint(vertex).Distance(new GeoLineString([edges.Positions[i - 1], edges.Positions[i]]))!.Value);
                }
            }

            return result;
        }
    }

    /// <summary>
    /// <c>start, positions</c>: rings on the globe, that can cross the 180th meridian or go around a pole. Whether a polygon
    /// contains a position does not depend on the direction of its rings, on the sphere. The split along the 180th meridian
    /// and the label do not depend on the position each ring starts at when the exterior ring goes around a pole, and are
    /// on the globe.
    /// </summary>
    [FuzzTarget("geo-globe-polygon", MaxLength = 512)]
    [FuzzSeedSource(nameof(GetGlobePolygonSeeds))]
    internal static void GlobePolygonTarget(byte start, ReadOnlySpan<byte> data)
    {
        var (rings, tested) = ReadPolygons(data, scale: 1);
        GeoPosition[][] globeRings = [.. rings.Select(ring => Array.ConvertAll(ring, ToGlobe))];
        if (globeRings.Length is 0)
            return;

        var polygon = new GeoPolygon(globeRings);
        var reversed = new GeoPolygon(globeRings.Select(ring => ring.Reverse()));

        // No arc between the two poles is shorter than the others
        var joinsPoles = globeRings.Any(ring => ring.Where((position, i) => Math.Abs(position.Latitude - ring[(i + 1) % ring.Length].Latitude) is 180).Any());
        foreach (var position in joinsPoles ? [] : tested.SelectMany(ring => ring).Select(ToGlobe))
        {
            FuzzAssert.Equal(polygon.Contains(position, GeoEdgeType.Geodesic), reversed.Contains(position, GeoEdgeType.Geodesic), $"Whether the polygon contains {Describe(position)} depends on the direction of its rings: {Describe(polygon)}");
        }

        var split = polygon.SplitAtAntimeridian();
        Exercise(split);

        // A polygon without area has no part to keep: its positions are returned
        FuzzAssert.True(!split.CrossesAntimeridian || split.GetPositions().SequenceEqual(polygon.GetPositions()), $"The split polygon crosses the 180th meridian: {Describe(polygon)} becomes {Describe(split)}");
        var label = polygon.LabelPosition!.Value;
        FuzzAssert.True(Math.Abs(label.Longitude) <= 180 && Math.Abs(label.Latitude) <= 90, $"The label {Describe(label)} is outside of the globe: {Describe(polygon)}");

        if (GetTurn(globeRings[0]) is 0)
            return;

        var rotated = new GeoPolygon(globeRings.Select(ring => Rotate(ring, start)));
        FuzzAssert.True(Math.Abs(GetArea(split) - GetArea(rotated.SplitAtAntimeridian())) <= 1e-3, $"The split depends on the first position of the rings: {Describe(polygon)}");
        var rotatedLabel = rotated.LabelPosition!.Value;
        FuzzAssert.True(Math.Abs(label.Longitude - rotatedLabel.Longitude) <= 1e-6 && Math.Abs(label.Latitude - rotatedLabel.Latitude) <= 1e-6, $"The label {Describe(label)} is {Describe(rotatedLabel)} from another first position: {Describe(polygon)}");

        // Whole longitudes that never are ±180 nor half a turn apart twice, so that the way of each edge is not ambiguous
        static GeoPosition ToGlobe(GeoPosition position) => new(Math.IEEERemainder((position.Longitude * 1.4) + 0.05, 360), Math.Clamp(position.Latitude, -90, 90));

        static GeoPosition[] Rotate(GeoPosition[] ring, int start)
        {
            // The position that closes the ring is not one of its vertices
            var open = ring.Length > 1 && ring[0] == ring[^1] ? ring[..^1] : ring;
            var index = start % open.Length;
            return [.. open[index..], .. open[..index]];
        }

        static double GetTurn(GeoPosition[] ring)
        {
            var turn = 0.0;
            for (var i = 0; i < ring.Length; i++)
            {
                turn += Math.IEEERemainder(ring[(i + 1) % ring.Length].Longitude - ring[i].Longitude, 360);
            }

            return Math.Round(turn / 360, MidpointRounding.ToEven);
        }
    }

    private static bool ContainsPosition(GeoGeometry geometry, GeoPosition position) =>
        geometry.GetSimpleGeometries().OfType<GeoPolygon>().Any(polygon => polygon.Contains(position));

    /// <summary>Checks that no ring goes twice through a position, except to close itself.</summary>
    private static void AssertSimpleRings(GeoGeometry? geometry)
    {
        foreach (var ring in geometry?.GetSimpleGeometries().OfType<GeoPolygon>().SelectMany(polygon => polygon.Rings) ?? [])
        {
            FuzzAssert.True(ring[0] == ring[^1] && ring.Distinct().Count() == ring.Count - 1, $"A ring goes twice through a position: {Describe(ring)}");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetDistanceSeeds()
    {
        yield return ("parallel", [0, 10, 0, 0, 10, 0, 20, 0, GeometrySeparator, 0, 5, 10, 5, 20, 5]);
        yield return ("crossing", [1, 0, 0, 0, 10, 10, GeometrySeparator, 0, 10, 10, 0]);
        yield return ("far", [0, 20, 0x81, 0xD0, 0x82, 0xD1, GeometrySeparator, 0x7F, 48, 0x7E, 47]);
        yield return ("points", [2, 200, 1, 1, GeometrySeparator, 50, 60]);

        // Enough edges to sort them: two sine waves
        var waves = new List<byte> { 2, 30 };
        for (var line = 0; line < 2; line++)
        {
            for (var i = 0; i < 60; i++)
            {
                waves.Add((byte)i);
                waves.Add((byte)((line * 50) + (10 * Math.Sin(i / 4.0)) + 12));
            }

            waves.Add(GeometrySeparator);
        }

        yield return ("waves", waves.ToArray());
    }

    private static IEnumerable<(string Name, byte[] Data)> GetGlobePolygonSeeds()
    {
        yield return ("antarctica", [2, 0, 0xBA, 60, 0xB8, 120, 0xBC, 0xC4, 0xBA, GeometrySeparator, 10, 0xB0, 10, 0, 100, 0xA7]);
        yield return ("arctic-with-hole", [1, 0, 60, 85, 62, 0xAB, 61, RingSeparator, 0xF6, 75, 10, 75, 10, 80, 0xF6, 80, GeometrySeparator, 0, 78, 50, 78]);
        yield return ("fiji", [0, 120, 0xF0, 0x88, 0xF0, 0x88, 0xEC, 120, 0xEC, GeometrySeparator, 0x7F, 0xEE, 0, 0]);
        yield return ("square", [0, 0, 0, 40, 0, 40, 40, 0, 40, GeometrySeparator, 20, 20, 20, 0, 0, 0]);
    }
}
