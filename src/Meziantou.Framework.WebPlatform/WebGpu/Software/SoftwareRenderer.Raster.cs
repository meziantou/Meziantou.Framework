using System.Runtime.InteropServices;

namespace Meziantou.Framework.WebPlatform.WebGpu;

internal sealed partial class SoftwareRenderer
{
    /// <summary>The subpixel precision of the rasterizer: the positions are snapped to 1/256 of a pixel.</summary>
    private const double SubpixelScale = 256;

    /// <summary>
    /// The guard band of the triangles, relative to the view volume: a triangle whose vertices are in front of the eye and within
    /// the band is not clipped against the x and y planes, as GPUs do: the rasterizer visits only the pixels of the drawable area,
    /// and the quads of the triangle are shaded together (a clipped triangle is split in a fan of triangles, whose quads along the
    /// inner edges would be shaded once per triangle, with different helper invocations). The band keeps the edge functions exact.
    /// </summary>
    private const double GuardBand = 16;

    // The planes that clip the primitives: the 4 planes of x and y, the near and far planes, then the clip distances
    private const int DepthPlane = 4;
    private const int FarPlane = 5;
    private const int ClipDistancePlane = 6;

    /// <summary>
    /// The distance of a vertex to a plane of the view volume, or one of its clip distances
    /// (https://gpuweb.github.io/gpuweb/#primitive-clipping): the vertex is kept when it is not negative.
    /// </summary>
    private static double GetPlaneDistance(ClipVertex vertex, int plane, bool unclippedDepth)
    {
        var position = vertex.Position;
        return plane switch
        {
            0 => position[3] + position[0],
            1 => position[3] - position[0],
            2 => position[3] + position[1],
            3 => position[3] - position[1],

            // Without the clipping of the depth, only the vertices behind the eye are clipped
            DepthPlane => unclippedDepth ? position[3] - 1e-30 : position[2],
            FarPlane => unclippedDepth ? 0 : position[3] - position[2],
            _ => vertex.ClipDistances[plane - ClipDistancePlane],
        };
    }

    /// <summary>
    /// Computes the point of a clipped edge, at the parameter <paramref name="t"/> in clip space. The varyings interpolated
    /// without perspective are linear in the framebuffer, so they use the parameter of the projected point.
    /// </summary>
    private static ClipVertex Lerp(DrawContext context, ClipVertex a, ClipVertex b, double t)
    {
        static void Mix(double[] x, double[] y, double t, double[] result)
        {
            for (var i = 0; i < result.Length; i++)
            {
                result[i] = x[i] + ((y[i] - x[i]) * t);
            }
        }

        var vertex = context.RentClippedVertex();
        var varyings = vertex.Varyings;
        Mix(a.Position, b.Position, t, vertex.Position);
        Mix(a.Varyings, b.Varyings, t, varyings);
        Mix(a.ClipDistances, b.ClipDistances, t, vertex.ClipDistances);
        var linearComponents = context.Program.LinearComponents;
        var w = vertex.Position[3];
        if (w != 0)
        {
            var screenT = t * b.Position[3] / w;
            for (var i = 0; i < varyings.Length && i < linearComponents.Length; i++)
            {
                if (linearComponents[i])
                {
                    varyings[i] = a.Varyings[i] + ((b.Varyings[i] - a.Varyings[i]) * screenT);
                }
            }
        }

        return vertex;
    }

    /// <summary>Projects a clip position to the framebuffer (https://gpuweb.github.io/gpuweb/#coordinate-systems) with the viewport.</summary>
    private ScreenVertex Project(ClipVertex vertex)
    {
        var w = vertex.Position[3];
        var (x, y, z) = (vertex.Position[0] / w, vertex.Position[1] / w, vertex.Position[2] / w);
        var viewport = _viewport;
        var screenX = viewport.X + ((x + 1) * 0.5 * viewport.Width);
        var screenY = viewport.Y + ((1 - y) * 0.5 * viewport.Height);
        var depth = viewport.MinDepth + (z * (viewport.MaxDepth - viewport.MinDepth));
        return new ScreenVertex(SnapToSubpixel(screenX), SnapToSubpixel(screenY), depth, 1 / w, vertex.Varyings);
    }

    private static double SnapToSubpixel(double value) => Math.Round(value * SubpixelScale, MidpointRounding.ToEven) / SubpixelScale;

    /// <summary>The pixels that can be drawn: the scissor rectangle in the attachments.</summary>
    private (int MinX, int MinY, int MaxX, int MaxY) GetDrawableArea()
    {
        var minX = Math.Max(0, _scissor.X);
        var minY = Math.Max(0, _scissor.Y);
        var maxX = Math.Min((int)_pass.Width, _scissor.X + _scissor.Width) - 1;
        var maxY = Math.Min((int)_pass.Height, _scissor.Y + _scissor.Height) - 1;
        return (minX, minY, maxX, maxY);
    }

    // ---- Triangles

    private void DrawTriangle(DrawContext context, ClipVertex corner0, ClipVertex corner1, ClipVertex corner2, uint primitiveIndex)
    {
        static bool IsInGuardBand(ClipVertex vertex)
        {
            var position = vertex.Position;
            return position[3] > 0 && Math.Abs(position[0]) <= GuardBand * position[3] && Math.Abs(position[1]) <= GuardBand * position[3];
        }

        // Sutherland-Hodgman clipping of the triangle in homogeneous coordinates
        context.ReleaseClippedVertices();
        var inGuardBand = IsInGuardBand(corner0) && IsInGuardBand(corner1) && IsInGuardBand(corner2);
        var unclippedDepth = context.Descriptor.Primitive.UnclippedDepth;
        var planeCount = ClipDistancePlane + context.Program.ClipDistanceCount;
        var (polygon, clipped) = (_polygon, _clippedPolygon);
        polygon.Clear();
        polygon.Add(corner0);
        polygon.Add(corner1);
        polygon.Add(corner2);
        for (var plane = inGuardBand ? DepthPlane : 0; plane < planeCount && polygon.Count > 0; plane++)
        {
            clipped.Clear();
            var current = polygon[0];
            var d0 = GetPlaneDistance(current, plane, unclippedDepth);
            for (var i = 0; i < polygon.Count; i++)
            {
                var next = polygon[i + 1 == polygon.Count ? 0 : i + 1];
                var d1 = GetPlaneDistance(next, plane, unclippedDepth);
                if (d0 >= 0)
                {
                    clipped.Add(current);
                }

                if ((d0 >= 0) != (d1 >= 0))
                {
                    clipped.Add(Lerp(context, current, next, d0 / (d0 - d1)));
                }

                (current, d0) = (next, d1);
            }

            (polygon, clipped) = (clipped, polygon);
        }

        if (polygon.Count < 3)
            return;

        var first = Project(polygon[0]);
        var previous = Project(polygon[1]);
        for (var i = 2; i < polygon.Count; i++)
        {
            var next = Project(polygon[i]);
            RasterizeTriangle(context, first, previous, next, corner0.Varyings, primitiveIndex);
            previous = next;
        }
    }

    /// <summary>The edge function: positive when the point is on the right of the edge from a to b (the y axis points down).</summary>
    private static double Edge(in ScreenVertex a, in ScreenVertex b, double x, double y) => ((b.X - a.X) * (y - a.Y)) - ((b.Y - a.Y) * (x - a.X));

    /// <summary>The top-left rule (https://gpuweb.github.io/gpuweb/#rasterization): a sample on a top or a left edge is covered.</summary>
    private static bool IsTopLeft(in ScreenVertex a, in ScreenVertex b) => (a.Y == b.Y && b.X > a.X) || b.Y < a.Y;

    private static bool IsInside(double edge, bool topLeft) => edge > 0 || (edge == 0 && topLeft);

    private void RasterizeTriangle(DrawContext context, ScreenVertex v0, ScreenVertex v1, ScreenVertex v2, double[] provoking, uint primitiveIndex)
    {
        var area = Edge(v0, v1, v2.X, v2.Y);
        if (area == 0 || double.IsNaN(area))
            return;

        // The y axis of the framebuffer points down: a counter-clockwise triangle has a negative area
        var primitiveState = context.Descriptor.Primitive;
        var counterClockwise = area < 0;
        var front = primitiveState.FrontFace == GpuFrontFace.Ccw ? counterClockwise : !counterClockwise;
        if ((primitiveState.CullMode == GpuCullMode.Front && front) || (primitiveState.CullMode == GpuCullMode.Back && !front))
            return;

        if (area < 0)
        {
            (v1, v2) = (v2, v1);
            area = -area;
        }

        var primitive = _primitive;
        primitive.SetTriangle(v0, v1, v2, area);
        primitive.Provoking = provoking;
        primitive.IsFrontFacing = front;
        primitive.Index = primitiveIndex;
        primitive.DepthBias = GetDepthBias(context, v0, v1, v2, area);
        var (minX, minY, maxX, maxY) = GetDrawableArea();
        minX = Math.Max(minX, (int)Math.Floor(Math.Min(v0.X, Math.Min(v1.X, v2.X))));
        minY = Math.Max(minY, (int)Math.Floor(Math.Min(v0.Y, Math.Min(v1.Y, v2.Y))));
        maxX = Math.Min(maxX, (int)Math.Ceiling(Math.Max(v0.X, Math.Max(v1.X, v2.X))));
        maxY = Math.Min(maxY, (int)Math.Ceiling(Math.Max(v0.Y, Math.Max(v1.Y, v2.Y))));

        // A triangle of the guard band can be larger than the viewport
        var viewport = _viewport;
        var (left, top, right, bottom) = (SnapToSubpixel(viewport.X), SnapToSubpixel(viewport.Y), SnapToSubpixel(viewport.X + viewport.Width), SnapToSubpixel(viewport.Y + viewport.Height));
        minX = Math.Max(minX, (int)Math.Floor(left));
        minY = Math.Max(minY, (int)Math.Floor(top));
        maxX = Math.Min(maxX, (int)Math.Ceiling(right) - 1);
        maxY = Math.Min(maxY, (int)Math.Ceiling(bottom) - 1);

        // The samples of the pixels that an edge of the viewport crosses are tested one by one
        var hasPixelBounds = double.IsInteger(left) && double.IsInteger(top) && double.IsInteger(right) && double.IsInteger(bottom);
        primitive.SampleBounds = hasPixelBounds ? null : (left, top, right, bottom);
        RasterizeQuads(context, primitive, minX, minY, maxX, maxY);
    }

    /// <summary>The depth bias of a triangle (https://gpuweb.github.io/gpuweb/#abstract-opdef-biased-fragment-depth).</summary>
    private static double GetDepthBias(DrawContext context, in ScreenVertex v0, in ScreenVertex v1, in ScreenVertex v2, double area)
    {
        if (context.Descriptor.DepthStencil is not { } state || (state.DepthBias == 0 && state.DepthBiasSlopeScale == 0))
            return 0;

        // The slope of the depth: the gradient of the plane of the triangle
        var dzdx = (((v1.Z - v0.Z) * (v2.Y - v0.Y)) - ((v2.Z - v0.Z) * (v1.Y - v0.Y))) / -area;
        var dzdy = (((v2.Z - v0.Z) * (v1.X - v0.X)) - ((v1.Z - v0.Z) * (v2.X - v0.X))) / -area;
        var maxSlope = Math.Max(Math.Abs(dzdx), Math.Abs(dzdy));
        double r;
        switch (state.Format)
        {
            case GpuTextureFormat.Depth16unorm:
                r = 1.0 / 65536;
                break;
            case GpuTextureFormat.Depth24plus or GpuTextureFormat.Depth24plusStencil8:
                r = 1.0 / 16777216;
                break;
            default:
            {
                // A float format: the precision of the largest depth of the triangle
                var maxDepth = Math.Max(Math.Abs(v0.Z), Math.Max(Math.Abs(v1.Z), Math.Abs(v2.Z)));
                var exponent = maxDepth > 0 ? Math.ILogB(maxDepth) : -126;
                r = Math.ScaleB(1, exponent - 23);
                break;
            }
        }

        var bias = (state.DepthBias * r) + (state.DepthBiasSlopeScale * maxSlope);
        if (state.DepthBiasClamp > 0)
            return Math.Min(bias, state.DepthBiasClamp);

        if (state.DepthBiasClamp < 0)
            return Math.Max(bias, state.DepthBiasClamp);

        return bias;
    }

    /// <summary>Shades the quads of a bounding box that have a covered pixel (the other pixels of the quad are helpers), by batches.</summary>
    private void RasterizeQuads(DrawContext context, Primitive primitive, int minX, int minY, int maxX, int maxY)
    {
        if (minX > maxX || minY > maxY)
            return;

        // A shader that runs per sample shades all the quads for a sample, then for the next one
        var passes = context.IsPerSample ? _samplePositions.Length : 1;
        for (var pass = 0; pass < passes; pass++)
        {
            var sample = context.IsPerSample ? pass : -1;
            for (var y = minY & ~1; y <= maxY; y += 2)
            {
                // Only the quads near the primitive are visited. Each one counts as a statement, and each row too, so that the
                // rasterization and the output merger of the primitives are bounded by the budget
                var (left, right) = primitive.GetHorizontalRange(y, y + 2);
                var rowMinX = (int)Math.Clamp(Math.Floor(left) - 1, minX, maxX);
                var rowMaxX = (int)Math.Clamp(Math.Ceiling(right) + 1, minX, maxX);
                context.Charge(1 + Math.Max(0, ((rowMaxX - (rowMinX & ~1)) / 2) + 1));
                for (var x = rowMinX & ~1; x <= rowMaxX; x += 2)
                {
                    var hasTop = y >= minY;
                    var hasBottom = y + 1 <= maxY;
                    var hasLeft = x >= minX;
                    var hasRight = x + 1 <= maxX;
                    var topLeft = hasTop && hasLeft ? GetCoverage(primitive, x, y) : 0;
                    var topRight = hasTop && hasRight ? GetCoverage(primitive, x + 1, y) : 0;
                    var bottomLeft = hasBottom && hasLeft ? GetCoverage(primitive, x, y + 1) : 0;
                    var bottomRight = hasBottom && hasRight ? GetCoverage(primitive, x + 1, y + 1) : 0;
                    if ((topLeft | topRight | bottomLeft | bottomRight) != 0)
                    {
                        context.AddQuad(primitive, sample, x, y, topLeft, topRight, bottomLeft, bottomRight);
                    }
                }
            }

            context.ShadeQuads(primitive, sample);
        }
    }

    /// <summary>The samples of a pixel that the primitive covers (a bit per sample).</summary>
    private uint GetCoverage(Primitive primitive, int x, int y)
    {
        var positions = _samplePositions;
        var coverage = 0u;
        for (var s = 0; s < positions.Length; s++)
        {
            if (primitive.Covers(x + positions[s].X, y + positions[s].Y))
            {
                coverage |= 1u << s;
            }
        }

        return coverage;
    }

    // The primitive being drawn, and the polygons of its clipping: they are reused by the next primitives
    private readonly Primitive _primitive = new();
    private readonly List<ClipVertex> _polygon = [];
    private readonly List<ClipVertex> _clippedPolygon = [];

    /// <summary>The weights of the vertices of a primitive at a point; zero for the vertices that a line or a point does not have.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct VertexWeights(double W0, double W1, double W2);

    private enum PrimitiveShape
    {
        Triangle,
        Line,
        Point,
    }

    /// <summary>A rasterized primitive: its vertices in the framebuffer, the values of its first vertex (flat interpolation), its facing.</summary>
    private sealed class Primitive
    {
        private PrimitiveShape _shape;
        private ScreenVertex _v0;
        private ScreenVertex _v1;
        private ScreenVertex _v2;

        // A triangle
        private double _area;
        private bool _topLeft0;
        private bool _topLeft1;
        private bool _topLeft2;

        // A line
        private double _dx;
        private double _dy;
        private double _length2;

        public double[] Provoking { get; set; } = [];

        public bool IsFrontFacing { get; set; }

        public uint Index { get; set; }

        public double DepthBias { get; set; }

        /// <summary>The bounds of the samples of a triangle, or null when they are the ones of the visited pixels.</summary>
        public (double Left, double Top, double Right, double Bottom)? SampleBounds { get; set; }

        /// <summary>Sets the vertices of a triangle whose area is positive.</summary>
        public void SetTriangle(in ScreenVertex v0, in ScreenVertex v1, in ScreenVertex v2, double area)
        {
            _shape = PrimitiveShape.Triangle;
            (_v0, _v1, _v2) = (v0, v1, v2);
            _area = area;
            _topLeft0 = IsTopLeft(v1, v2);
            _topLeft1 = IsTopLeft(v2, v0);
            _topLeft2 = IsTopLeft(v0, v1);
        }

        /// <summary>Sets the vertices of a line whose length is not zero.</summary>
        public void SetLine(in ScreenVertex v0, in ScreenVertex v1)
        {
            _shape = PrimitiveShape.Line;
            (_v0, _v1, _v2) = (v0, v1, default);
            _dx = v1.X - v0.X;
            _dy = v1.Y - v0.Y;
            _length2 = (_dx * _dx) + (_dy * _dy);
            IsFrontFacing = true;
            DepthBias = 0;
        }

        public void SetPoint(in ScreenVertex vertex)
        {
            _shape = PrimitiveShape.Point;
            (_v0, _v1, _v2) = (vertex, default, default);
            IsFrontFacing = true;
            DepthBias = 0;
        }

        /// <summary>Whether the primitive covers a point (https://gpuweb.github.io/gpuweb/#rasterization).</summary>
        public bool Covers(double x, double y)
        {
            switch (_shape)
            {
                case PrimitiveShape.Triangle:
                    return IsInside(Edge(_v1, _v2, x, y), _topLeft0) && IsInside(Edge(_v2, _v0, x, y), _topLeft1) && IsInside(Edge(_v0, _v1, x, y), _topLeft2)
                        && (SampleBounds is not { } bounds || (x >= bounds.Left && x < bounds.Right && y >= bounds.Top && y < bounds.Bottom));

                // The parallelogram of width 1 around the segment, along the minor axis (https://gpuweb.github.io/gpuweb/#line-rasterization)
                case PrimitiveShape.Line when Math.Abs(_dx) >= Math.Abs(_dy):
                {
                    var t = (x - _v0.X) / _dx;
                    return t >= 0 && t < 1 && Math.Abs(y - (_v0.Y + (t * _dy))) < 0.5;
                }

                case PrimitiveShape.Line:
                {
                    var t = (y - _v0.Y) / _dy;
                    return t >= 0 && t < 1 && Math.Abs(x - (_v0.X + (t * _dx))) < 0.5;
                }

                // A square of 1 pixel centered on the point
                default:
                    return x >= _v0.X - 0.5 && x < _v0.X + 0.5 && y >= _v0.Y - 0.5 && y < _v0.Y + 0.5;
            }
        }

        /// <summary>
        /// A range that contains the x coordinates of the points covered between two y coordinates, or infinities. The rounding
        /// errors are much lower than a pixel: the caller adds a margin, and <see cref="Covers"/> decides.
        /// </summary>
        public (double Left, double Right) GetHorizontalRange(double top, double bottom)
        {
            var (left, right) = (double.NegativeInfinity, double.PositiveInfinity);
            switch (_shape)
            {
                case PrimitiveShape.Triangle:
                    ClipToEdge(_v1, _v2, top, bottom, ref left, ref right);
                    ClipToEdge(_v2, _v0, top, bottom, ref left, ref right);
                    ClipToEdge(_v0, _v1, top, bottom, ref left, ref right);
                    break;

                // The points are at less than half a pixel of a point of the segment, on the minor axis
                case PrimitiveShape.Line when _dy != 0:
                {
                    var x0 = _v0.X + ((top - 0.5 - _v0.Y) / _dy * _dx);
                    var x1 = _v0.X + ((bottom + 0.5 - _v0.Y) / _dy * _dx);
                    left = Math.Min(x0, x1) - 0.5;
                    right = Math.Max(x0, x1) + 0.5;
                    break;
                }
            }

            return (left, right);
        }

        /// <summary>Clips a horizontal range to the inner side of an edge, between two y coordinates.</summary>
        private static void ClipToEdge(in ScreenVertex a, in ScreenVertex b, double top, double bottom, ref double left, ref double right)
        {
            var dy = b.Y - a.Y;
            if (dy == 0)
                return;

            // The inner side of an edge that goes down is on its left, since the area is positive
            var slope = (b.X - a.X) / dy;
            var x0 = a.X + ((top - a.Y) * slope);
            var x1 = a.X + ((bottom - a.Y) * slope);
            if (dy > 0)
            {
                right = Math.Min(right, Math.Max(x0, x1));
            }
            else
            {
                left = Math.Max(left, Math.Min(x0, x1));
            }
        }

        /// <summary>The weights of the vertices (in the framebuffer, without perspective) at a point.</summary>
        public VertexWeights GetWeights(double x, double y)
        {
            switch (_shape)
            {
                case PrimitiveShape.Triangle:
                    return new VertexWeights(Edge(_v1, _v2, x, y) / _area, Edge(_v2, _v0, x, y) / _area, Edge(_v0, _v1, x, y) / _area);
                case PrimitiveShape.Line:
                {
                    var t = Math.Clamp((((x - _v0.X) * _dx) + ((y - _v0.Y) * _dy)) / _length2, 0, 1);
                    return new VertexWeights(1 - t, t, 0);
                }

                default:
                    return new VertexWeights(1, 0, 0);
            }
        }

        /// <summary>The weights of the vertices for the values that are linear in the space of the scene.</summary>
        public VertexWeights ApplyPerspective(in VertexWeights weights)
        {
            var w0 = weights.W0 * _v0.InverseW;
            var w1 = weights.W1 * _v1.InverseW;
            var w2 = weights.W2 * _v2.InverseW;
            var sum = 0.0 + w0 + w1 + w2;
            return sum != 0 ? new VertexWeights(w0 / sum, w1 / sum, w2 / sum) : new VertexWeights(w0, w1, w2);
        }

        public double GetInverseW(in VertexWeights weights) => 0.0 + (weights.W0 * _v0.InverseW) + (weights.W1 * _v1.InverseW) + (weights.W2 * _v2.InverseW);

        /// <summary>The depth at a point, added to an offset.</summary>
        public double GetDepth(in VertexWeights weights, double offset) => offset + (weights.W0 * _v0.Z) + (weights.W1 * _v1.Z) + (weights.W2 * _v2.Z);

        /// <summary>The value of a component of the varyings at a point.</summary>
        public double GetVarying(in VertexWeights weights, int component)
        {
            var value = 0.0 + (weights.W0 * _v0.Varyings[component]);
            if (_shape != PrimitiveShape.Point)
            {
                value += weights.W1 * _v1.Varyings[component];
            }

            if (_shape == PrimitiveShape.Triangle)
            {
                value += weights.W2 * _v2.Varyings[component];
            }

            return value;
        }
    }

    // ---- Lines and points

    private void DrawLine(DrawContext context, ClipVertex a, ClipVertex b, uint primitiveIndex)
    {
        double start = 0, end = 1;
        var unclippedDepth = context.Descriptor.Primitive.UnclippedDepth;
        var planeCount = ClipDistancePlane + context.Program.ClipDistanceCount;
        for (var plane = 0; plane < planeCount; plane++)
        {
            var d0 = GetPlaneDistance(a, plane, unclippedDepth);
            var d1 = GetPlaneDistance(b, plane, unclippedDepth);
            if (d0 < 0 && d1 < 0)
                return;

            if (d0 < 0)
            {
                start = Math.Max(start, d0 / (d0 - d1));
            }
            else if (d1 < 0)
            {
                end = Math.Min(end, d0 / (d0 - d1));
            }
        }

        if (start > end)
            return;

        context.ReleaseClippedVertices();
        var p0 = Project(start > 0 ? Lerp(context, a, b, start) : a);
        var p1 = Project(end < 1 ? Lerp(context, a, b, end) : b);
        if (p0.X == p1.X && p0.Y == p1.Y)
            return;

        var primitive = _primitive;
        primitive.SetLine(p0, p1);
        primitive.Provoking = a.Varyings;
        primitive.Index = primitiveIndex;
        var (minX, minY, maxX, maxY) = GetDrawableArea();
        minX = Math.Max(minX, (int)Math.Floor(Math.Min(p0.X, p1.X) - 1));
        minY = Math.Max(minY, (int)Math.Floor(Math.Min(p0.Y, p1.Y) - 1));
        maxX = Math.Min(maxX, (int)Math.Ceiling(Math.Max(p0.X, p1.X) + 1));
        maxY = Math.Min(maxY, (int)Math.Ceiling(Math.Max(p0.Y, p1.Y) + 1));
        RasterizeQuads(context, primitive, minX, minY, maxX, maxY);
    }

    private void DrawPoint(DrawContext context, ClipVertex vertex, uint primitiveIndex)
    {
        var unclippedDepth = context.Descriptor.Primitive.UnclippedDepth;
        var planeCount = ClipDistancePlane + context.Program.ClipDistanceCount;
        for (var plane = 0; plane < planeCount; plane++)
        {
            if (GetPlaneDistance(vertex, plane, unclippedDepth) < 0)
                return;
        }

        var point = Project(vertex);
        var primitive = _primitive;
        primitive.SetPoint(point);
        primitive.Provoking = vertex.Varyings;
        primitive.Index = primitiveIndex;
        var (minX, minY, maxX, maxY) = GetDrawableArea();
        minX = Math.Max(minX, (int)Math.Floor(point.X - 0.5));
        minY = Math.Max(minY, (int)Math.Floor(point.Y - 0.5));
        maxX = Math.Min(maxX, (int)Math.Floor(point.X + 0.5));
        maxY = Math.Min(maxY, (int)Math.Floor(point.Y + 0.5));
        RasterizeQuads(context, primitive, minX, minY, maxX, maxY);
    }
}
