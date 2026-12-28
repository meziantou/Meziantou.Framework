using System.Runtime.InteropServices;

namespace Meziantou.Framework.Geo.Internals;

/// <summary>The geodesic distance between two geometries.</summary>
/// <remarks>
/// The edges are straight lines in degrees, as for the other operations. The shortest distance between two geometries that
/// do not meet is between a vertex of one and a point of an edge (or a point) of the other. The vertices and the edges are
/// in trees of circles, which are searched from the nearest ones: the pairs that cannot be nearer than the best one found so
/// far are skipped without being visited one by one, and none is stored. When too many are visited, as for long edges next to
/// each other, the search goes on with <see cref="EdgeTree"/>.
/// </remarks>
internal static partial class GeoDistance
{
    /// <summary>The largest ratio between a distance on the ellipsoid and the distance on the sphere, with a margin.</summary>
    private const double CandidateRatio = 1.02;

    /// <summary>The largest radius of curvature of the WGS 84 ellipsoid, at the poles, in meters: an edge is not longer than on a sphere of this radius.</summary>
    private const double MaxEarthRadius = 6_399_594;

    /// <summary>The precision of the position of the nearest point of an edge, in meters. The error on the distance is much smaller.</summary>
    private const double PositionPrecision = 1e-6;

    /// <summary>The number of vertices and edges from which they are sorted, so that those that are close to each other are in the same circle.</summary>
    private const int MinCountToSort = 16;

    /// <summary>The number of times an edge is cut in two to find whether it can be near a position.</summary>
    private const int MaxBisections = 12;

    /// <summary>The longest piece of an edge, in degrees, on which the distance to a position is supposed to decrease then increase.</summary>
    private const double MaxPieceDegrees = 10;

    /// <summary>The work, for each vertex and edge, after which the trees that support long edges are used: they cost more for each edge.</summary>
    private const int MaxOperationsPerItem = 128;

    /// <summary>The cost of the comparison of a vertex and an edge, compared to the one of a pair of nodes.</summary>
    private const int OperationsPerPair = 64;

    private const double DegreesToRadians = Math.PI / 180;

    private const string UnsupportedLongitudeMessage = "The longitudes of the lines and polygons must be between -100,000 and 100,000: the operations work on longitudes and latitudes, in degrees.";

    public static double? GetDistance(GeoGeometry first, GeoGeometry other, CancellationToken cancellationToken) => GetDistance(first, other, MaxOperationsPerItem, cancellationToken);

    /// <summary>Gets the distance between two geometries, with another work after which the trees that support long edges are used: 0 to always use them.</summary>
    internal static double? GetDistance(GeoGeometry first, GeoGeometry other, int maxOperationsPerItem, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var a = new Parts(first);
        var b = new Parts(other);
        if (a.Vertices.Count == 0 || b.Vertices.Count == 0)
            return null;

        if (a.HasLongitudesOutOfRange)
            throw new InvalidOperationException(UnsupportedLongitudeMessage);

        if (b.HasLongitudesOutOfRange)
            throw new ArgumentException(UnsupportedLongitudeMessage, nameof(other));

        if (Intersects(a, b, maxOperationsPerItem, cancellationToken))
            return 0;

        // The nearest pair has a vertex of a geometry and an edge or a point of the other one. The points of the first one are
        // vertices too: only its edges are compared with the vertices of the second one.
        var isSorted = Math.Min(a.Vertices.Count, b.Vertices.Count) >= MinCountToSort;
        var search = new Search(maxOperationsPerItem, cancellationToken);
        search.Run(a.Vertices, b.Segments, b.Points, isSorted);
        if (a.Segments.Count > 0)
        {
            search.Run(b.Vertices, a.Segments, points: [], isSorted);
        }

        return search.Best;
    }

    /// <summary>Estimates the nearest position of an edge on an equirectangular map whose scale is right at the latitude of the position.</summary>
    private static double EstimateNearest(GeoPosition vertex, Segment segment)
    {
        var scale = Math.Cos(vertex.Latitude * DegreesToRadians);
        var dx = (segment.End.Longitude - segment.Start.Longitude) * scale;
        var dy = segment.End.Latitude - segment.Start.Latitude;
        var lengthSquared = (dx * dx) + (dy * dy);
        if (lengthSquared == 0)
            return 0;

        var t = ((((vertex.Longitude - segment.Start.Longitude) * scale) * dx) + ((vertex.Latitude - segment.Start.Latitude) * dy)) / lengthSquared;
        return Math.Clamp(t, 0, 1);
    }

    /// <summary>
    /// Gets the distance between a position and an edge: a golden-section search on the distance on the sphere, over the whole edge or around its nearest part when it is long, then
    /// on the distance on the ellipsoid around the position it finds. The estimate and the ends are used when they are nearer.
    /// </summary>
    private static double Refine(GeoPosition vertex, Segment segment, double estimate)
    {
        var (low, high) = FindNearestPiece(vertex, segment);
        var spherical = Minimize(t => vertex.GetDistance(segment.At(t)), low, high, 1e-6);
        var t = Minimize(t => Geodesic.GetDistance(vertex, segment.At(t)), Math.Max(0, spherical - 0.1), Math.Min(1, spherical + 0.1), PositionPrecision / Math.Max(1, segment.MaxLength));
        var bestDistance = Geodesic.GetDistance(vertex, segment.At(t));
        foreach (var value in (ReadOnlySpan<double>)[estimate, spherical, 0, 1])
        {
            bestDistance = Math.Min(bestDistance, Geodesic.GetDistance(vertex, segment.At(value)));
        }

        return bestDistance;
    }

    /// <summary>Finds the part of an edge around its nearest position, on the sphere: a long edge can have several positions that are nearer than the ones around them.</summary>
    private static (double Low, double High) FindNearestPiece(GeoPosition vertex, Segment segment)
    {
        var length = Math.Max(segment.MaxLongitude - segment.MinLongitude, segment.MaxLatitude - segment.MinLatitude);
        var count = (int)Math.Min(Math.Ceiling(length / MaxPieceDegrees), 100);
        if (count <= 2)
            return (0, 1);

        var best = 0;
        var bestDistance = double.PositiveInfinity;
        for (var i = 0; i <= count; i++)
        {
            var distance = vertex.GetDistance(segment.At((double)i / count));
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = i;
            }
        }

        return (Math.Max(0, best - 1) / (double)count, Math.Min(count, best + 1) / (double)count);
    }

    /// <summary>Finds the minimum of a function that decreases then increases, with a golden-section search.</summary>
    private static double Minimize(Func<double, double> function, double low, double high, double precision)
    {
        var invPhi = (Math.Sqrt(5) - 1) / 2;
        var c = high - (invPhi * (high - low));
        var d = low + (invPhi * (high - low));
        var fc = function(c);
        var fd = function(d);
        for (var i = 0; i < 100 && high - low > Math.Max(precision, 1e-14); i++)
        {
            if (fc < fd)
            {
                high = d;
                d = c;
                fd = fc;
                c = high - (invPhi * (high - low));
                fc = function(c);
            }
            else
            {
                low = c;
                c = d;
                fc = fd;
                d = low + (invPhi * (high - low));
                fd = function(d);
            }
        }

        return (low + high) / 2;
    }

    /// <summary>Gets a value indicating whether two geometries meet: an edge of one crosses or touches an edge of the other, or a part of one is inside a polygon of the other.</summary>
    private static bool Intersects(Parts a, Parts b, int maxOperationsPerItem, CancellationToken cancellationToken)
    {
        if (a.Segments.Count > 0 && b.Segments.Count > 0)
        {
            var isSorted = Math.Min(a.Segments.Count, b.Segments.Count) >= MinCountToSort;
            var first = Tree.Create(a.Segments, points: [], isSorted);
            var second = Tree.Create(b.Segments, points: [], isSorted);

            // The bounds of long edges overlap although they are far from each other
            var budget = a.HasUsualCoordinates && b.HasUsualCoordinates ? (long)maxOperationsPerItem * (a.Segments.Count + b.Segments.Count) : long.MaxValue;
            if (SegmentsIntersect(first, first.Root, second, second.Root, ref budget, cancellationToken))
                return true;

            if (budget < 0 && SegmentsIntersect(a, b, cancellationToken))
                return true;
        }

        return IsInside(a.Representatives, b.Polygons) || IsInside(b.Representatives, a.Polygons);

        bool IsInside(List<GeoPosition> positions, List<(GeoPolygon Polygon, GeoBounds Bounds)> polygons)
        {
            foreach (var position in positions)
            {
                foreach (var (polygon, bounds) in polygons)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (bounds.Contains(position) && polygon.Contains(position))
                        return true;
                }
            }

            return false;
        }
    }

    /// <summary>Finds an edge of a tree that crosses or touches an edge of another one, until the budget is below zero.</summary>
    private static bool SegmentsIntersect(Tree first, int firstIndex, Tree second, int secondIndex, ref long budget, CancellationToken cancellationToken)
    {
        if (--budget < 0)
            return false;

        if ((budget & 0xFFF) == 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
        }

        ref readonly var a = ref first.Nodes[firstIndex];
        ref readonly var b = ref second.Nodes[secondIndex];
        if (!(a.MinLongitude <= b.MaxLongitude && b.MinLongitude <= a.MaxLongitude && a.MinLatitude <= b.MaxLatitude && b.MinLatitude <= a.MaxLatitude))
            return false;

        if (a.IsLeaf && b.IsLeaf)
        {
            var (p, q) = (first.Segments[a.Item], second.Segments[b.Item]);
            return SegmentsIntersect(p.Start, p.End, q.Start, q.End);
        }

        // The largest box is cut in two
        if (b.IsLeaf || (!a.IsLeaf && a.Size >= b.Size))
        {
            return SegmentsIntersect(first, a.Left, second, secondIndex, ref budget, cancellationToken)
                || SegmentsIntersect(first, a.Right, second, secondIndex, ref budget, cancellationToken);
        }

        return SegmentsIntersect(first, firstIndex, second, b.Left, ref budget, cancellationToken)
            || SegmentsIntersect(first, firstIndex, second, b.Right, ref budget, cancellationToken);
    }

    /// <summary>Finds an edge of a geometry that crosses or touches an edge of another one, whatever the length of the edges.</summary>
    private static bool SegmentsIntersect(Parts a, Parts b, CancellationToken cancellationToken)
    {
        Segment[] segments = [.. a.Segments, .. b.Segments];
        var items = new SegmentPairFinder<IntersectionVisitor>.Item[segments.Length];
        var magnitude = 1.0;
        for (var i = 0; i < segments.Length; i++)
        {
            var (start, end) = segments[i];
            items[i] = new(start.Longitude, start.Latitude, end.Longitude, end.Latitude, isSecondSet: i >= a.Segments.Count);
            magnitude = Math.Max(magnitude, Math.Max(Math.Max(Math.Abs(start.Longitude), Math.Abs(start.Latitude)), Math.Max(Math.Abs(end.Longitude), Math.Abs(end.Latitude))));
        }

        // The reach is larger than the rounding errors of the test of a pair
        return !new SegmentPairFinder<IntersectionVisitor>(items, magnitude * 1e-10, new IntersectionVisitor(segments), cancellationToken).Run();
    }

    /// <summary>Stops the search at the first pair of edges that cross or touch each other.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly struct IntersectionVisitor(Segment[] segments) : ISegmentPairVisitor
    {
        public bool Visit(int first, int second, double left, double right) =>
            !SegmentsIntersect(segments[first].Start, segments[first].End, segments[second].Start, segments[second].End);
    }

    private static bool SegmentsIntersect(GeoPosition p1, GeoPosition p2, GeoPosition q1, GeoPosition q2)
    {
        var d1 = Orientation(q1, q2, p1);
        var d2 = Orientation(q1, q2, p2);
        var d3 = Orientation(p1, p2, q1);
        var d4 = Orientation(p1, p2, q2);
        if (((d1 > 0 && d2 < 0) || (d1 < 0 && d2 > 0)) && ((d3 > 0 && d4 < 0) || (d3 < 0 && d4 > 0)))
            return true;

        return (d1 == 0 && OnSegment(q1, q2, p1))
            || (d2 == 0 && OnSegment(q1, q2, p2))
            || (d3 == 0 && OnSegment(p1, p2, q1))
            || (d4 == 0 && OnSegment(p1, p2, q2));

        static double Orientation(GeoPosition a, GeoPosition b, GeoPosition c) => ((b.Longitude - a.Longitude) * (c.Latitude - a.Latitude)) - ((b.Latitude - a.Latitude) * (c.Longitude - a.Longitude));

        static bool OnSegment(GeoPosition a, GeoPosition b, GeoPosition c) =>
            Math.Min(a.Longitude, b.Longitude) <= c.Longitude && c.Longitude <= Math.Max(a.Longitude, b.Longitude) &&
            Math.Min(a.Latitude, b.Latitude) <= c.Latitude && c.Latitude <= Math.Max(a.Latitude, b.Latitude);
    }

    /// <summary>Finds the nearest pair of two trees.</summary>
    private sealed class Search(int maxOperationsPerItem, CancellationToken cancellationToken)
    {
        private Tree _vertices = null!;
        private Tree _targets = null!;
        private long _operations;
        private long _maxOperations;

        /// <summary>Gets the shortest distance found so far.</summary>
        public double Best { get; private set; } = double.PositiveInfinity;

        private bool IsOverBudget => _operations > _maxOperations;

        /// <summary>Compares the vertices of a geometry to the points and edges of another one.</summary>
        public void Run(List<GeoPosition> vertices, List<Segment> segments, List<GeoPosition> points, bool isSorted)
        {
            _vertices = Tree.Create(vertices, isSorted);
            _targets = Tree.Create(segments, points, isSorted);
            _operations = 0;
            _maxOperations = (long)maxOperationsPerItem * (vertices.Count + segments.Count + points.Count);
            Visit(_vertices.Root, _targets.Root);
            if (!IsOverBudget)
                return;

            // The pairs that are left out are not nearer than the best distance: it is the same as with a search from the start
            var edges = EdgeTree.Create(segments, points, cancellationToken);
            for (var i = 0; i < vertices.Count; i++)
            {
                edges.Visit(this, _vertices.GetLeaf(i));
            }
        }

        /// <summary>Compares a vertex to an edge, which can be a point.</summary>
        public void VisitEdge(GeoPosition vertex, Segment segment)
        {
            CountOperations(OperationsPerPair);
            var estimate = EstimateNearest(vertex, segment);
            Best = Math.Min(Best, Geodesic.GetDistance(vertex, segment.At(estimate)));
            if (segment.Start == segment.End)
                return;

            if (CanBeNearer(vertex, segment, 0, Geodesic.GetDistance(vertex, segment.Start), 1, Geodesic.GetDistance(vertex, segment.End), MaxBisections))
            {
                Best = Math.Min(Best, Refine(vertex, segment, estimate));
            }
        }

        public void CountOperations(int count)
        {
            var previous = _operations;
            _operations += count;
            if ((previous ^ _operations) >= 1024)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }
        }

        private void Visit(int vertexIndex, int targetIndex)
        {
            CountOperations(1);
            if (IsOverBudget)
                return;

            ref readonly var vertex = ref _vertices.Nodes[vertexIndex];
            ref readonly var target = ref _targets.Nodes[targetIndex];
            if (vertex.IsLeaf && target.IsLeaf)
            {
                VisitPair(_vertices.Points[vertex.Item], target);
                return;
            }

            // The largest circle is cut in two, and its nearest part is searched first: the other one can often be skipped
            if (target.IsLeaf || (!vertex.IsLeaf && vertex.Radius >= target.Radius))
            {
                VisitNearestFirst(vertex.Left, targetIndex, vertex.Right, targetIndex);
            }
            else
            {
                VisitNearestFirst(vertexIndex, target.Left, vertexIndex, target.Right);
            }
        }

        private void VisitNearestFirst(int vertex1, int target1, int vertex2, int target2)
        {
            var bound1 = GetLowerBound(_vertices.Nodes[vertex1], _targets.Nodes[target1]);
            var bound2 = GetLowerBound(_vertices.Nodes[vertex2], _targets.Nodes[target2]);
            if (bound2 < bound1)
            {
                (vertex1, target1, bound1, vertex2, target2, bound2) = (vertex2, target2, bound2, vertex1, target1, bound1);
            }

            if (!(bound1 >= Best))
            {
                Visit(vertex1, target1);
            }

            if (!(bound2 >= Best))
            {
                Visit(vertex2, target2);
            }
        }

        private void VisitPair(GeoPosition vertex, in Node target)
        {
            if (target.Item >= _targets.Segments.Count)
            {
                Best = Math.Min(Best, Geodesic.GetDistance(vertex, _targets.Points[target.Item - _targets.Segments.Count]));
                return;
            }

            VisitEdge(vertex, _targets.Segments[target.Item]);
        }

        /// <summary>Gets a distance that is not more than the one between any two positions of two circles: the distance between their centers, less their radiuses.</summary>
        public double GetLowerBound(in Node a, in Node b)
        {
            var radius = a.Radius + b.Radius;
            var spherical = Node.GetSphericalDistance(a, b);

            // The distance on the ellipsoid is only computed when it can change whether the pair is skipped
            var bound = (spherical / CandidateRatio) - radius;
            if (bound >= Best || (spherical * CandidateRatio) - radius < Best)
                return bound;

            // For nearly antipodal positions, the bound is as accurate as the distance: within 0.5%
            return Math.Max(bound, Geodesic.GetDistance(a.Center, b.Center) - radius);
        }

        /// <summary>
        /// Gets a value indicating whether a piece of an edge may have a position nearer than the best distance:
        /// <see langword="false"/> only when it has none. The distances are those of the ends of the piece.
        /// </summary>
        private bool CanBeNearer(GeoPosition vertex, Segment segment, double start, double startDistance, double end, double endDistance, int bisections)
        {
            var middle = (start + end) / 2;
            var middleDistance = Geodesic.GetDistance(vertex, segment.At(middle));
            var length = segment.MaxLength * (end - start);
            var bound = middleDistance - (length / 2);
            if (bound >= Best)
                return false;

            if (bound > 0)
            {
                // Along the piece, the distance is above the line between the distances of its ends, except for its curvature:
                // the one of a circle around the vertex, and the one of an edge that is straight in degrees
                var curvature = (1 / bound) + (3 * segment.MaxTangent / GeoPosition.EarthRadius);
                if (Math.Min(startDistance, endDistance) - (1.1 * length * length / 8 * curvature) >= Best)
                    return false;
            }

            if (bisections == 0)
                return true;

            return CanBeNearer(vertex, segment, start, startDistance, middle, middleDistance, bisections - 1)
                || CanBeNearer(vertex, segment, middle, middleDistance, end, endDistance, bisections - 1);
        }
    }

    /// <summary>A binary tree of circles around vertices, or around edges and points. The children of a node are before it.</summary>
    private sealed class Tree
    {
        private Tree(IReadOnlyList<Segment> segments, IReadOnlyList<GeoPosition> points, Node[] leaves)
        {
            Segments = segments;
            Points = points;
            Nodes = new Node[(leaves.Length * 2) - 1];
            leaves.CopyTo(Nodes, 0);
            var next = leaves.Length;
            for (var i = 0; next < Nodes.Length; i += 2)
            {
                Nodes[next++] = Node.CreateParent(Nodes, i, i + 1);
            }
        }

        public Node[] Nodes { get; }

        public int Root => Nodes.Length - 1;

        /// <summary>Gets a vertex, in the order of the tree, and its circle.</summary>
        public Leaf GetLeaf(int index) => new(Points[Nodes[index].Item], Nodes[index]);

        public IReadOnlyList<Segment> Segments { get; }

        public IReadOnlyList<GeoPosition> Points { get; }

        public static Tree Create(IReadOnlyList<GeoPosition> vertices, bool isSorted) => Create(segments: [], vertices, isSorted);

        /// <summary>Creates a tree whose items are the edges, then the points.</summary>
        public static Tree Create(IReadOnlyList<Segment> segments, IReadOnlyList<GeoPosition> points, bool isSorted)
        {
            var leaves = new Node[segments.Count + points.Count];
            for (var i = 0; i < leaves.Length; i++)
            {
                leaves[i] = Node.CreateLeaf(i < segments.Count ? segments[i] : new Segment(points[i - segments.Count], points[i - segments.Count]), i);
            }

            if (isSorted)
            {
                var order = PackedRTree.GetHilbertOrder(Array.ConvertAll(leaves, leaf => new GeoBounds(leaf.MinLongitude, leaf.MinLatitude, leaf.MaxLongitude, leaf.MaxLatitude)));
                leaves = Array.ConvertAll(order, index => leaves[index]);
            }

            return new Tree(segments, points, leaves);
        }

        [StructLayout(LayoutKind.Auto)]
        public readonly record struct Leaf(GeoPosition Position, Node Node);
    }

    /// <summary>A circle around an edge, a point, or the circles of two other nodes, and their bounds in degrees.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly struct Node
    {
        // The center on a sphere of radius 1
        private double X { get; init; }

        private double Y { get; init; }

        private double Z { get; init; }

        private double CenterLongitude { get; init; }

        private double CenterLatitude { get; init; }

        public GeoPosition Center => new(CenterLongitude, CenterLatitude);

        /// <summary>Gets a distance, in meters, that is not less than the one between the center and any position of the node, on the ellipsoid.</summary>
        public double Radius { get; private init; }

        public double MinLongitude { get; private init; }

        public double MinLatitude { get; private init; }

        public double MaxLongitude { get; private init; }

        public double MaxLatitude { get; private init; }

        /// <summary>Gets the index of the edge or of the point of a leaf, or -1.</summary>
        public int Item { get; private init; }

        public int Left { get; private init; }

        public int Right { get; private init; }

        public bool IsLeaf => Item >= 0;

        public double Size => (MaxLongitude - MinLongitude) + (MaxLatitude - MinLatitude);

        public static Node CreateLeaf(in Segment segment, int item)
        {
            var center = segment.At(0.5);
            var (sinLongitude, cosLongitude) = Math.SinCos(center.Longitude * DegreesToRadians);
            var (sinLatitude, cosLatitude) = Math.SinCos(center.Latitude * DegreesToRadians);
            return new Node
            {
                X = cosLatitude * cosLongitude,
                Y = cosLatitude * sinLongitude,
                Z = sinLatitude,
                CenterLongitude = center.Longitude,
                CenterLatitude = center.Latitude,
                Radius = segment.MaxLength / 2,
                MinLongitude = segment.MinLongitude,
                MinLatitude = segment.MinLatitude,
                MaxLongitude = segment.MaxLongitude,
                MaxLatitude = segment.MaxLatitude,
                Item = item,
            };
        }

        public static Node CreateParent(Node[] nodes, int left, int right)
        {
            ref readonly var a = ref nodes[left];
            ref readonly var b = ref nodes[right];
            var (x, y, z) = (a.X + b.X, a.Y + b.Y, a.Z + b.Z);
            var length = Math.Sqrt((x * x) + (y * y) + (z * z));

            // Nothing is in the middle of two antipodal centers
            var center = length > 1e-9 ? new Node { X = x / length, Y = y / length, Z = z / length } : a;
            return new Node
            {
                X = center.X,
                Y = center.Y,
                Z = center.Z,
                CenterLongitude = Math.Atan2(center.Y, center.X) / DegreesToRadians,
                CenterLatitude = Math.Asin(Math.Clamp(center.Z, -1, 1)) / DegreesToRadians,
                Radius = Math.Max((GetSphericalDistance(center, a) * CandidateRatio) + a.Radius, (GetSphericalDistance(center, b) * CandidateRatio) + b.Radius),
                MinLongitude = Math.Min(a.MinLongitude, b.MinLongitude),
                MinLatitude = Math.Min(a.MinLatitude, b.MinLatitude),
                MaxLongitude = Math.Max(a.MaxLongitude, b.MaxLongitude),
                MaxLatitude = Math.Max(a.MaxLatitude, b.MaxLatitude),
                Item = -1,
                Left = left,
                Right = right,
            };
        }

        /// <summary>Gets the distance between the centers of two nodes on the sphere of <see cref="GeoPosition.EarthRadius"/>, in meters.</summary>
        public static double GetSphericalDistance(in Node a, in Node b)
        {
            var (x, y, z) = (a.X - b.X, a.Y - b.Y, a.Z - b.Z);
            return 2 * GeoPosition.EarthRadius * Math.Asin(Math.Min(1, Math.Sqrt((x * x) + (y * y) + (z * z)) / 2));
        }
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Segment(GeoPosition Start, GeoPosition End)
    {
        public double MinLongitude => Math.Min(Start.Longitude, End.Longitude);

        public double MaxLongitude => Math.Max(Start.Longitude, End.Longitude);

        public double MinLatitude => Math.Min(Start.Latitude, End.Latitude);

        public double MaxLatitude => Math.Max(Start.Latitude, End.Latitude);

        /// <summary>Gets the largest scale of the longitudes along the edge.</summary>
        public double MaxScale
        {
            get
            {
                var (min, max) = (MinLatitude, MaxLatitude);
                if (min < -90 || max > 90 || (min <= 0 && max >= 0))
                    return 1;

                return Math.Cos(Math.Min(Math.Abs(min), Math.Abs(max)) * DegreesToRadians);
            }
        }

        /// <summary>Gets a length, in meters, that is not less than the one of the edge on the ellipsoid.</summary>
        public double MaxLength
        {
            get
            {
                var dx = (End.Longitude - Start.Longitude) * MaxScale;
                var dy = End.Latitude - Start.Latitude;
                return Math.Sqrt((dx * dx) + (dy * dy)) * DegreesToRadians * MaxEarthRadius;
            }
        }

        /// <summary>Gets the largest tangent of the latitudes along the edge, without its sign.</summary>
        public double MaxTangent
        {
            get
            {
                var latitude = Math.Max(Math.Abs(MinLatitude), Math.Abs(MaxLatitude));
                return latitude < 90 ? Math.Tan(latitude * DegreesToRadians) : double.PositiveInfinity;
            }
        }

        public GeoPosition At(double t) => new(Start.Longitude + ((End.Longitude - Start.Longitude) * t), Start.Latitude + ((End.Latitude - Start.Latitude) * t));
    }

    /// <summary>The points, edges and polygons of a geometry.</summary>
    private sealed class Parts
    {
        public Parts(GeoGeometry geometry)
        {
            foreach (var simple in geometry.GetSimpleGeometries())
            {
                switch (simple)
                {
                    case GeoPoint point:
                        Points.Add(point.Position);
                        Vertices.Add(point.Position);
                        Representatives.Add(point.Position);
                        break;

                    case GeoLineString lineString:
                        AddLine(lineString.Positions, closed: false);
                        break;

                    case GeoPolygon polygon:
                        foreach (var ring in polygon.Rings)
                        {
                            AddLine(ring, closed: true);
                        }

                        if (polygon.GetBounds() is { } bounds)
                        {
                            Polygons.Add((polygon, bounds));
                        }

                        break;
                }
            }
        }

        public List<GeoPosition> Points { get; } = [];

        public List<Segment> Segments { get; } = [];

        public List<GeoPosition> Vertices { get; } = [];

        /// <summary>A position of each part: when no edges cross, a part is inside a polygon when this position is.</summary>
        public List<GeoPosition> Representatives { get; } = [];

        public List<(GeoPolygon Polygon, GeoBounds Bounds)> Polygons { get; } = [];

        /// <summary>Gets a value indicating whether the coordinates are finite and small enough to be compared with their usual precision.</summary>
        public bool HasUsualCoordinates => Vertices.TrueForAll(position => Math.Abs(position.Longitude) <= PolygonCombiner.MaxCoordinate && Math.Abs(position.Latitude) <= PolygonCombiner.MaxCoordinate);

        /// <summary>Gets a value indicating whether an edge can go around the globe hundreds of times: the search cuts it in pieces of a few degrees.</summary>
        public bool HasLongitudesOutOfRange => Segments.Exists(segment => Math.Abs(segment.Start.Longitude) > PolygonCombiner.MaxCoordinate || Math.Abs(segment.End.Longitude) > PolygonCombiner.MaxCoordinate);

        private void AddLine(IReadOnlyList<GeoPosition> positions, bool closed)
        {
            if (positions.Count == 0)
                return;

            Representatives.Add(positions[0]);
            Vertices.AddRange(positions);
            if (positions.Count == 1)
            {
                Points.Add(positions[0]);
                return;
            }

            for (var i = 0; i + 1 < positions.Count; i++)
            {
                Segments.Add(new Segment(positions[i], positions[i + 1]));
            }

            if (closed && (positions[0].Longitude != positions[^1].Longitude || positions[0].Latitude != positions[^1].Latitude))
            {
                Segments.Add(new Segment(positions[^1], positions[0]));
            }
        }
    }
}
