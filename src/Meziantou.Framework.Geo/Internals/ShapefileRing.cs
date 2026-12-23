namespace Meziantou.Framework.Geo.Internals;

/// <summary>A ring of a shapefile polygon, with what the search of the ring that contains it needs, computed once.</summary>
internal sealed class ShapefileRing
{
    // The number of vertices of a ring tested against another ring: the rings of a shapefile may cross each other
    // slightly, so the majority of a few vertices decides
    private const int SampleCount = 9;

    // The number of edges, or of blocks of edges, under a node of the tree of the latitudes
    private const int BlockSize = 16;

    // The distance from 1 to the next double
    private const double MachineEpsilon = 1.0 / (1L << 52);

    private GeoPosition[]? _vertexSamples;
    private GeoPosition[]? _edgeSamples;
    private (double Min, double Max)[][]? _latitudes;

    public ShapefileRing(GeoPosition[] positions)
    {
        Positions = positions;
        SignedArea = ShapefileRings.GetSignedArea(positions);
        Orientation = ShapefileRings.GetOrientation(positions);
        Bounds = GeoBounds.FromPositions(positions) ?? default;
    }

    private enum Location
    {
        Outside,
        Inside,
        Edge,
    }

    public GeoPosition[] Positions { get; }

    public double SignedArea { get; }

    public double Orientation { get; }

    public GeoBounds Bounds { get; }

    /// <summary>Gets a value that indicates whether this ring contains another one, which may touch it.</summary>
    /// <param name="inner">The other ring.</param>
    /// <param name="containsSameRing">The result when the other ring follows the edges of this one.</param>
    public bool Contains(ShapefileRing inner, bool containsSameRing)
    {
        // A vertex on an edge does not tell the side of the ring. When they all are on the edges, the other ring is made
        // of chords of this one: the middles of its edges tell it.
        return ContainsMajority(inner._vertexSamples ??= GetSamples(inner.Positions))
            ?? ContainsMajority(inner._edgeSamples ??= GetSamples(GetMiddles(inner.Positions)))
            ?? containsSameRing;
    }

    private bool? ContainsMajority(GeoPosition[] samples)
    {
        var inside = 0;
        var outside = 0;
        foreach (var sample in samples)
        {
            switch (Locate(sample))
            {
                case Location.Inside:
                    inside++;
                    break;

                case Location.Outside:
                    outside++;
                    break;
            }
        }

        return inside + outside is 0 ? null : inside > outside;
    }

    // The samples do not depend on the direction or on the first vertex of the ring, so neither does the result
    private static GeoPosition[] GetSamples(IEnumerable<GeoPosition> positions)
    {
        var sorted = positions
            .Select(position => (position.Longitude, position.Latitude))
            .Distinct()
            .Order()
            .ToArray();
        var count = Math.Min(SampleCount, sorted.Length);
        var samples = new GeoPosition[count];
        for (var i = 0; i < count; i++)
        {
            var (longitude, latitude) = sorted[(int)((long)i * sorted.Length / count)];
            samples[i] = new GeoPosition(longitude, latitude);
        }

        return samples;
    }

    private static IEnumerable<GeoPosition> GetMiddles(GeoPosition[] ring)
    {
        for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
        {
            if (ring[i].Longitude != ring[j].Longitude || ring[i].Latitude != ring[j].Latitude)
                yield return new GeoPosition((ring[i].Longitude + ring[j].Longitude) / 2, (ring[i].Latitude + ring[j].Latitude) / 2);
        }
    }

    // Even-odd rule, as GeoPolygon.Contains, that only reads the edges at the latitude of the position
    private Location Locate(GeoPosition position)
    {
        var latitudes = _latitudes ??= CreateLatitudes(Positions);
        var inside = false;
        return Visit(latitudes.Length - 1, 0) ? Location.Edge : inside ? Location.Inside : Location.Outside;

        // Returns true when the position is on an edge
        bool Visit(int level, int first)
        {
            var nodes = latitudes[level];
            var end = Math.Min(first + BlockSize, nodes.Length);
            for (var i = first; i < end; i++)
            {
                if (!(nodes[i].Min <= position.Latitude && nodes[i].Max >= position.Latitude))
                    continue;

                if (level > 0 ? Visit(level - 1, i * BlockSize) : VisitEdges(i * BlockSize))
                    return true;
            }

            return false;
        }

        bool VisitEdges(int first)
        {
            var end = Math.Min(first + BlockSize, Positions.Length);
            for (var i = first; i < end; i++)
            {
                // Each edge from its lower end, so that the rounding does not depend on the direction of the ring
                var previous = Positions[i == 0 ? Positions.Length - 1 : i - 1];
                var (a, b) = Positions[i].Latitude <= previous.Latitude ? (Positions[i], previous) : (previous, Positions[i]);
                if (IsOnEdge(a, b, position))
                    return true;

                if ((a.Latitude > position.Latitude) != (b.Latitude > position.Latitude) &&
                    position.Longitude < ((b.Longitude - a.Longitude) * (position.Latitude - a.Latitude) / (b.Latitude - a.Latitude)) + a.Longitude)
                {
                    inside = !inside;
                }
            }

            return false;
        }
    }

    /// <summary>Gets a value that indicates whether a position is on an edge, to the rounding of its coordinates.</summary>
    private static bool IsOnEdge(GeoPosition a, GeoPosition b, GeoPosition position)
    {
        if (!(position.Latitude >= a.Latitude && position.Latitude <= b.Latitude && position.Longitude >= Math.Min(a.Longitude, b.Longitude) && position.Longitude <= Math.Max(a.Longitude, b.Longitude)))
            return false;

        var (dx, dy) = (b.Longitude - a.Longitude, b.Latitude - a.Latitude);
        var cross = (dx * (position.Latitude - a.Latitude)) - (dy * (position.Longitude - a.Longitude));

        // The position is in the box of the edge: its coordinates are not larger than the ones of the ends
        var magnitude = Math.Max(Math.Max(Math.Abs(a.Longitude), Math.Abs(b.Longitude)), Math.Max(Math.Abs(a.Latitude), Math.Abs(b.Latitude)));
        return Math.Abs(cross) <= 4 * MachineEpsilon * magnitude * (Math.Abs(dx) + dy);
    }

    /// <summary>Gets the ranges of the latitudes of the blocks of consecutive edges, then of the blocks of these blocks, up to a single block. The edge <c>i</c> ends at the position <c>i</c>.</summary>
    private static (double Min, double Max)[][] CreateLatitudes(GeoPosition[] ring)
    {
        var levels = new List<(double Min, double Max)[]>();
        var level = new (double Min, double Max)[(ring.Length + BlockSize - 1) / BlockSize];
        for (var i = 0; i < level.Length; i++)
        {
            var range = EmptyRange;
            for (var j = i * BlockSize; j < Math.Min((i + 1) * BlockSize, ring.Length); j++)
            {
                range = Extend(range, ring[j].Latitude, ring[j].Latitude);
                var previous = ring[j == 0 ? ring.Length - 1 : j - 1].Latitude;
                range = Extend(range, previous, previous);
            }

            level[i] = range;
        }

        levels.Add(level);
        while (level.Length > BlockSize)
        {
            var parent = new (double Min, double Max)[(level.Length + BlockSize - 1) / BlockSize];
            for (var i = 0; i < parent.Length; i++)
            {
                var range = EmptyRange;
                for (var j = i * BlockSize; j < Math.Min((i + 1) * BlockSize, level.Length); j++)
                {
                    range = Extend(range, level[j].Min, level[j].Max);
                }

                parent[i] = range;
            }

            levels.Add(parent);
            level = parent;
        }

        return [.. levels];
    }

    private static (double Min, double Max) EmptyRange => (double.PositiveInfinity, double.NegativeInfinity);

    // The comparisons ignore the NaN values: the edges that have one do not cross any latitude
    private static (double Min, double Max) Extend((double Min, double Max) range, double min, double max) => (min < range.Min ? min : range.Min, max > range.Max ? max : range.Max);
}
