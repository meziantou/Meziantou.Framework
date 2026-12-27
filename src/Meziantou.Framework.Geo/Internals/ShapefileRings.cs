namespace Meziantou.Framework.Geo.Internals;

/// <summary>Groups the rings of a shapefile polygon into polygons, and computes the orientation of a ring.</summary>
internal static class ShapefileRings
{
    /// <summary>
    /// Groups rings into a <see cref="GeoPolygon"/> or a <see cref="GeoMultiPolygon"/>. The clockwise rings are exterior
    /// rings and the counterclockwise rings are holes, each assigned to the smallest exterior ring that contains it; a hole
    /// in no exterior ring becomes a polygon. When no ring is clockwise, the orientation is ignored: a ring is a hole when
    /// it is in an odd number of rings.
    /// </summary>
    /// <param name="rings">The rings.</param>
    /// <param name="budget">The limit of the work, or <see langword="null"/> for the one of the number of positions.</param>
    /// <exception cref="FormatException">The rings overlap too much (<see cref="ShapefileRingBudget"/>).</exception>
    public static GeoGeometry? Assemble(List<GeoPosition[]> rings, ShapefileRingBudget? budget = null)
    {
        if (rings.Count is 0)
            return null;

        if (rings.Count is 1)
            return GeoPolygon.FromOwnedArrays([.. rings]);

        var infos = rings.ConvertAll(ring => new ShapefileRing(ring));

        budget ??= ShapefileRingBudget.Create(rings.Sum(ring => (long)ring.Length));

        // A ring whose orientation cannot be computed (NaN, when the coordinates overflow) is an exterior ring, so it is never dropped
        var polygons = infos.Exists(info => !IsHole(info)) ? AssembleByOrientation(infos, budget) : AssembleByNesting(infos, budget);
        if (polygons.Count is 1)
            return GeoPolygon.FromOwnedArrays([.. polygons[0]]);

        // Each ring is in one polygon: the polygons keep the arrays the reader made
        return new GeoMultiPolygon(polygons.Select(polygon => GeoPolygon.FromOwnedArrays([.. polygon])));
    }

    /// <summary>
    /// Gets the orientation of a ring: negative when it is clockwise, positive when it is counterclockwise, 0 when it is
    /// flat. It is twice the signed area, with coordinates relative to the corner of the bounds of the ring so that the
    /// ones of a small ring do not cancel out, adding the terms of the edges in one order then in the other: reversing the ring
    /// negates each term exactly and swaps the two sums, so it negates the result exactly, and the reader and the writer
    /// agree on the orientation of a ring whatever the magnitude of its coordinates. The signed area alone does not, as the
    /// rounding of its sum depends on the order of its terms.
    /// </summary>
    public static double GetOrientation(IReadOnlyList<GeoPosition> ring)
    {
        var (originX, originY) = GetOrigin(ring);
        var forward = 0.0;
        for (var i = 0; i < ring.Count; i++)
        {
            forward += GetTerm(ring, i, originX, originY);
        }

        var backward = 0.0;
        for (var i = ring.Count - 1; i >= 0; i--)
        {
            backward += GetTerm(ring, i, originX, originY);
        }

        return forward + backward;
    }

    /// <summary>Gets the signed area of a ring in square degrees: negative when the ring is clockwise.</summary>
    public static double GetSignedArea(IReadOnlyList<GeoPosition> ring)
    {
        var (originX, originY) = GetOrigin(ring);
        var area = 0.0;
        for (var i = 0; i < ring.Count; i++)
        {
            area += GetTerm(ring, i, originX, originY);
        }

        return area / 2;
    }

    // The corner of the bounds does not depend on the direction or on the first position of the ring
    private static (double X, double Y) GetOrigin(IReadOnlyList<GeoPosition> ring)
    {
        var (x, y) = (double.PositiveInfinity, double.PositiveInfinity);
        for (var i = 0; i < ring.Count; i++)
        {
            x = Math.Min(x, ring[i].Longitude);
            y = Math.Min(y, ring[i].Latitude);
        }

        return (x, y);
    }

    private static double GetTerm(IReadOnlyList<GeoPosition> ring, int index, double originX, double originY)
    {
        var a = ring[index];
        var b = ring[(index + 1) % ring.Count];
        return ((a.Longitude - originX) * (b.Latitude - originY)) - ((b.Longitude - originX) * (a.Latitude - originY));
    }

    private static List<List<GeoPosition[]>> AssembleByOrientation(List<ShapefileRing> rings, ShapefileRingBudget budget)
    {
        var polygons = new List<List<GeoPosition[]>>();
        var exteriors = new List<(ShapefileRing Ring, List<GeoPosition[]> Polygon)>();
        foreach (var ring in rings)
        {
            if (!IsHole(ring))
            {
                var polygon = new List<GeoPosition[]> { ring.Positions };
                polygons.Add(polygon);

                // The area is not finite when the coordinates overflow: the ring cannot be compared to the others
                if (double.IsFinite(ring.SignedArea))
                {
                    exteriors.Add((ring, polygon));
                }
            }
        }

        // From the smallest one: the first exterior ring that contains a hole is its own
        exteriors = [.. exteriors.OrderBy(exterior => Math.Abs(exterior.Ring.SignedArea))];
        var index = new ShapefileRingIndex(exteriors.ConvertAll(exterior => exterior.Ring), budget);
        foreach (var ring in rings)
        {
            if (IsHole(ring))
            {
                var exterior = index.FindFirst(ring, afterIndex: -1, containsSameRing: true);
                if (exterior < 0)
                {
                    polygons.Add([ring.Positions]);
                }
                else
                {
                    exteriors[exterior].Polygon.Add(ring.Positions);
                }
            }
        }

        return polygons;
    }

    private static List<List<GeoPosition[]>> AssembleByNesting(List<ShapefileRing> rings, ShapefileRingBudget budget)
    {
        // From the smallest one: the first larger ring that contains a ring is its parent. The loop goes from the largest
        // one, so that the parent of a ring is placed before it.
        List<ShapefileRing> sorted = [.. rings.OrderByDescending(ring => Math.Abs(ring.SignedArea)).Reverse()];
        var index = new ShapefileRingIndex(sorted, budget);
        var polygons = new List<List<GeoPosition[]>>();
        var placed = new (int Depth, List<GeoPosition[]> Polygon)[sorted.Count];
        for (var i = sorted.Count - 1; i >= 0; i--)
        {
            var ring = sorted[i];
            var parentIndex = index.FindFirst(ring, afterIndex: i, containsSameRing: false);
            if (parentIndex >= 0 && placed[parentIndex].Depth % 2 is 0)
            {
                var parent = placed[parentIndex];
                parent.Polygon.Add(ring.Positions);
                placed[i] = (parent.Depth + 1, parent.Polygon);
            }
            else
            {
                var polygon = new List<GeoPosition[]> { ring.Positions };
                polygons.Add(polygon);
                placed[i] = (parentIndex >= 0 ? placed[parentIndex].Depth + 1 : 0, polygon);
            }
        }

        return polygons;
    }

    private static bool IsHole(ShapefileRing ring) => ring.Orientation > 0;
}
