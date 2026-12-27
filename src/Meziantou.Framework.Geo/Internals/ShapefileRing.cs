using System.Runtime.InteropServices;

namespace Meziantou.Framework.Geo.Internals;

/// <summary>A ring of a shapefile polygon, with what the search of the ring that contains it needs, computed once.</summary>
internal sealed class ShapefileRing
{
    // The number of vertices of a ring tested against another ring: the rings of a shapefile may cross each other
    // slightly, so the majority of a few vertices decides
    private const int SampleCount = 9;

    // The number of edges, or of blocks of edges, under a node of the tree of the blocks
    private const int BlockSize = 16;

    // The distance from 1 to the next double
    private const double MachineEpsilon = 1.0 / (1L << 52);

    private GeoPosition[]? _vertexSamples;
    private GeoPosition[]? _edgeSamples;
    private EdgeBlock[][]? _blocks;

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
    /// <param name="budget">The limit of the work of the search.</param>
    public bool Contains(ShapefileRing inner, bool containsSameRing, ShapefileRingBudget budget)
    {
        // A vertex on an edge does not tell the side of the ring. When they all are on the edges, the other ring is made
        // of chords of this one: the middles of its edges tell it.
        return ContainsMajority(inner._vertexSamples ??= GetSamples(inner.Positions), budget)
            ?? ContainsMajority(inner._edgeSamples ??= GetSamples(GetMiddles(inner.Positions)), budget)
            ?? containsSameRing;
    }

    private bool? ContainsMajority(GeoPosition[] samples, ShapefileRingBudget budget)
    {
        var inside = 0;
        var outside = 0;
        for (var i = 0; i < samples.Length; i++)
        {
            // The other samples cannot change the majority
            var remaining = samples.Length - i;
            if (inside > outside + remaining)
                return true;

            if (outside > inside + remaining)
                return false;

            switch (Locate(samples[i], budget))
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

    // Even-odd rule, as GeoPolygon.Contains, that only reads the edges around the position
    private Location Locate(GeoPosition position, ShapefileRingBudget budget)
    {
        // The edges of a single block are read: the caller already compared the boxes of the rings
        var blocks = Positions.Length <= BlockSize ? [] : _blocks ??= CreateBlocks(Positions);
        var inside = false;
        return (blocks.Length is 0 ? VisitEdges(0) : Visit(blocks.Length - 1, 0)) ? Location.Edge : inside ? Location.Inside : Location.Outside;

        // Returns true when the position is on an edge
        bool Visit(int level, int first)
        {
            budget.Charge();
            var nodes = blocks[level];
            var end = Math.Min(first + BlockSize, nodes.Length);
            for (var i = first; i < end; i++)
            {
                ref readonly var node = ref nodes[i];
                if (!(node.South <= position.Latitude && node.North >= position.Latitude) || position.Longitude > node.East)
                    continue;

                if (position.Longitude < node.West)
                {
                    // Every edge is at the east of the position, so the ones that cross its latitude are counted. They are
                    // consecutive: their number is odd when the first position and the last one are not on the same side.
                    var firstEdge = i * GetEdgeCount(level);
                    var lastEdge = Math.Min(firstEdge + GetEdgeCount(level), Positions.Length) - 1;
                    var start = Positions[firstEdge is 0 ? Positions.Length - 1 : firstEdge - 1];
                    inside ^= (start.Latitude > position.Latitude) != (Positions[lastEdge].Latitude > position.Latitude);
                    continue;
                }

                if (level > 0 ? Visit(level - 1, i * BlockSize) : VisitEdges(i * BlockSize))
                    return true;
            }

            return false;
        }

        bool VisitEdges(int first)
        {
            budget.Charge();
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

    /// <summary>Gets the blocks of consecutive edges, then the blocks of these blocks, up to a single node. The edge <c>i</c> ends at the position <c>i</c>.</summary>
    private static EdgeBlock[][] CreateBlocks(GeoPosition[] ring)
    {
        var levels = new List<EdgeBlock[]>();
        var level = new EdgeBlock[(ring.Length + BlockSize - 1) / BlockSize];
        for (var i = 0; i < level.Length; i++)
        {
            var first = i * BlockSize;
            var block = EdgeBlock.Empty.Extend(ring[first is 0 ? ring.Length - 1 : first - 1]);
            for (var j = first; j < Math.Min(first + BlockSize, ring.Length); j++)
            {
                block = block.Extend(ring[j]);
            }

            level[i] = block.WithMargin();
        }

        levels.Add(level);
        while (level.Length > BlockSize)
        {
            var parent = new EdgeBlock[(level.Length + BlockSize - 1) / BlockSize];
            for (var i = 0; i < parent.Length; i++)
            {
                var block = level[i * BlockSize];
                for (var j = (i * BlockSize) + 1; j < Math.Min((i + 1) * BlockSize, level.Length); j++)
                {
                    block = block.Union(level[j]);
                }

                parent[i] = block;
            }

            levels.Add(parent);
            level = parent;
        }

        return [.. levels];
    }

    // The number of edges under a node of a level
    private static int GetEdgeCount(int level) => (int)Math.Min(1L << (4 * (level + 1)), int.MaxValue / 2);

    /// <summary>
    /// The box of consecutive edges. The comparisons ignore the NaN latitudes, as the edges that have one do not cross any
    /// latitude.
    /// </summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct EdgeBlock(double West, double South, double East, double North)
    {
        // Beyond it, the computation of the position of an edge at a latitude can overflow
        private const double MaxCoordinate = 1e100;

        public static EdgeBlock Empty => new(double.PositiveInfinity, double.PositiveInfinity, double.NegativeInfinity, double.NegativeInfinity);

        public EdgeBlock Extend(GeoPosition position)
        {
            var (longitude, latitude) = (position.Longitude, position.Latitude);
            var hasLongitude = Math.Abs(longitude) <= MaxCoordinate && Math.Abs(latitude) <= MaxCoordinate;
            return new(
                Math.Min(West, hasLongitude ? longitude : double.NegativeInfinity),
                latitude < South ? latitude : South,
                Math.Max(East, hasLongitude ? longitude : double.PositiveInfinity),
                latitude > North ? latitude : North);
        }

        // The longitude of an edge at a latitude is computed: it can be out of the edge, by the rounding of the computation
        public EdgeBlock WithMargin()
        {
            var margin = 16 * MachineEpsilon * Math.Max(Math.Abs(West), Math.Abs(East));
            return this with { West = West - margin, East = East + margin };
        }

        public EdgeBlock Union(EdgeBlock other) => new(Math.Min(West, other.West), Math.Min(South, other.South), Math.Max(East, other.East), Math.Max(North, other.North));
    }
}
