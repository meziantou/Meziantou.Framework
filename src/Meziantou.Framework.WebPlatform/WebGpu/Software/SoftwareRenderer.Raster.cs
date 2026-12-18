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

    /// <summary>The planes of the view volume and the clip distances (https://gpuweb.github.io/gpuweb/#primitive-clipping): a vertex is kept when its distance is not negative.</summary>
    private List<Func<ClipVertex, double>> GetClipPlanes(DrawContext context, bool clipXY = true)
    {
        var planes = new List<Func<ClipVertex, double>>();
        if (clipXY)
        {
            planes.Add(static v => v.Position[3] + v.Position[0]);
            planes.Add(static v => v.Position[3] - v.Position[0]);
            planes.Add(static v => v.Position[3] + v.Position[1]);
            planes.Add(static v => v.Position[3] - v.Position[1]);
        }

        if (context.Descriptor.Primitive.UnclippedDepth)
        {
            planes.Add(static v => v.Position[3] - 1e-30);
        }
        else
        {
            planes.Add(static v => v.Position[2]);
            planes.Add(static v => v.Position[3] - v.Position[2]);
        }

        for (var i = 0; i < context.Program.ClipDistanceCount; i++)
        {
            var index = i;
            planes.Add(v => v.ClipDistances[index]);
        }

        return planes;
    }

    /// <summary>
    /// The point of a clipped edge, at the parameter <paramref name="t"/> in clip space. The varyings interpolated without
    /// perspective are linear in the framebuffer, so they use the parameter of the projected point.
    /// </summary>
    private static ClipVertex Lerp(ClipVertex a, ClipVertex b, double t, bool[] linearComponents)
    {
        static double[] Mix(double[] x, double[] y, double t)
        {
            var result = new double[x.Length];
            for (var i = 0; i < result.Length; i++)
            {
                result[i] = x[i] + ((y[i] - x[i]) * t);
            }

            return result;
        }

        var varyings = Mix(a.Varyings, b.Varyings, t);
        var w = a.Position[3] + ((b.Position[3] - a.Position[3]) * t);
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

        return new ClipVertex(Mix(a.Position, b.Position, t), varyings, Mix(a.ClipDistances, b.ClipDistances, t));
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
        return new ScreenVertex(Math.Round(screenX * SubpixelScale, MidpointRounding.ToEven) / SubpixelScale, Math.Round(screenY * SubpixelScale, MidpointRounding.ToEven) / SubpixelScale, depth, 1 / w, vertex.Varyings);
    }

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

    private void DrawTriangle(DrawContext context, ClipVertex[] corners, uint primitiveIndex)
    {
        // Sutherland-Hodgman clipping of the triangle in homogeneous coordinates
        var inGuardBand = Array.TrueForAll(corners, static v => v.Position[3] > 0 && Math.Abs(v.Position[0]) <= GuardBand * v.Position[3] && Math.Abs(v.Position[1]) <= GuardBand * v.Position[3]);
        var polygon = new List<ClipVertex>(corners);
        foreach (var plane in GetClipPlanes(context, clipXY: !inGuardBand))
        {
            if (polygon.Count == 0)
                break;

            var clipped = new List<ClipVertex>(polygon.Count + 2);
            for (var i = 0; i < polygon.Count; i++)
            {
                var current = polygon[i];
                var next = polygon[(i + 1) % polygon.Count];
                var d0 = plane(current);
                var d1 = plane(next);
                if (d0 >= 0)
                {
                    clipped.Add(current);
                }

                if ((d0 >= 0) != (d1 >= 0))
                {
                    clipped.Add(Lerp(current, next, d0 / (d0 - d1), context.Program.LinearComponents));
                }
            }

            polygon = clipped;
        }

        if (polygon.Count < 3)
            return;

        var projected = polygon.ConvertAll(Project);
        var provoking = corners[0].Varyings;
        for (var i = 1; i + 1 < projected.Count; i++)
        {
            RasterizeTriangle(context, projected[0], projected[i], projected[i + 1], provoking, primitiveIndex);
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

        var vertices = new[] { v0, v1, v2 };
        var depthBias = GetDepthBias(context, v0, v1, v2, area);
        var primitive = new Primitive
        {
            Vertices = vertices,
            Provoking = provoking,
            IsFrontFacing = front,
            Index = primitiveIndex,
            DepthBias = depthBias,
            Weights = (x, y) => [Edge(v1, v2, x, y) / area, Edge(v2, v0, x, y) / area, Edge(v0, v1, x, y) / area],
        };

        var topLeft0 = IsTopLeft(v1, v2);
        var topLeft1 = IsTopLeft(v2, v0);
        var topLeft2 = IsTopLeft(v0, v1);
        var (minX, minY, maxX, maxY) = GetDrawableArea();
        minX = Math.Max(minX, (int)Math.Floor(Math.Min(v0.X, Math.Min(v1.X, v2.X))));
        minY = Math.Max(minY, (int)Math.Floor(Math.Min(v0.Y, Math.Min(v1.Y, v2.Y))));
        maxX = Math.Min(maxX, (int)Math.Ceiling(Math.Max(v0.X, Math.Max(v1.X, v2.X))));
        maxY = Math.Min(maxY, (int)Math.Ceiling(Math.Max(v0.Y, Math.Max(v1.Y, v2.Y))));
        var positions = _samplePositions;
        RasterizeQuads(context, primitive, minX, minY, maxX, maxY, (x, y) =>
        {
            var coverage = 0u;
            for (var s = 0; s < positions.Length; s++)
            {
                var px = x + positions[s].X;
                var py = y + positions[s].Y;
                if (IsInside(Edge(v1, v2, px, py), topLeft0) && IsInside(Edge(v2, v0, px, py), topLeft1) && IsInside(Edge(v0, v1, px, py), topLeft2))
                {
                    coverage |= 1u << s;
                }
            }

            return coverage;
        });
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

    /// <summary>Visits the quads of a bounding box: the quads with a covered pixel are shaded (the other pixels of the quad are helpers).</summary>
    private static void RasterizeQuads(DrawContext context, Primitive primitive, int minX, int minY, int maxX, int maxY, Func<int, int, uint> coverage)
    {
        if (minX > maxX || minY > maxY)
            return;

        // Each visited quad counts as a statement, so that the rasterization and the output merger of the primitives are
        // bounded by the budget too
        context.Charge(((((long)maxX - (minX & ~1)) / 2) + 1) * ((((long)maxY - (minY & ~1)) / 2) + 1));
        for (var qy = minY & ~1; qy <= maxY; qy += 2)
        {
            for (var qx = minX & ~1; qx <= maxX; qx += 2)
            {
                var pixels = new QuadPixel[4];
                var any = false;
                for (var i = 0; i < 4; i++)
                {
                    var x = qx + (i & 1);
                    var y = qy + (i >> 1);
                    pixels[i].X = x;
                    pixels[i].Y = y;
                    if (x >= minX && x <= maxX && y >= minY && y <= maxY)
                    {
                        pixels[i].Coverage = coverage(x, y);
                        any |= pixels[i].Coverage != 0;
                    }
                }

                if (any)
                {
                    context.AddQuad(pixels);
                }
            }
        }

        context.ShadePrimitive(primitive);
    }

    // ---- Lines and points

    private void DrawLine(DrawContext context, ClipVertex[] corners, uint primitiveIndex)
    {
        var (a, b) = (corners[0], corners[1]);
        double start = 0, end = 1;
        foreach (var plane in GetClipPlanes(context))
        {
            var d0 = plane(a);
            var d1 = plane(b);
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

        var p0 = Project(start > 0 ? Lerp(a, b, start, context.Program.LinearComponents) : a);
        var p1 = Project(end < 1 ? Lerp(a, b, end, context.Program.LinearComponents) : b);
        var dx = p1.X - p0.X;
        var dy = p1.Y - p0.Y;
        var length2 = (dx * dx) + (dy * dy);
        if (length2 == 0)
            return;

        var xMajor = Math.Abs(dx) >= Math.Abs(dy);
        var primitive = new Primitive
        {
            Vertices = [p0, p1],
            Provoking = corners[0].Varyings,
            Index = primitiveIndex,
            Weights = (x, y) =>
            {
                var t = Math.Clamp((((x - p0.X) * dx) + ((y - p0.Y) * dy)) / length2, 0, 1);
                return [1 - t, t];
            },
        };

        // The parallelogram of width 1 around the segment, along the minor axis (https://gpuweb.github.io/gpuweb/#line-rasterization)
        var (minX, minY, maxX, maxY) = GetDrawableArea();
        minX = Math.Max(minX, (int)Math.Floor(Math.Min(p0.X, p1.X) - 1));
        minY = Math.Max(minY, (int)Math.Floor(Math.Min(p0.Y, p1.Y) - 1));
        maxX = Math.Min(maxX, (int)Math.Ceiling(Math.Max(p0.X, p1.X) + 1));
        maxY = Math.Min(maxY, (int)Math.Ceiling(Math.Max(p0.Y, p1.Y) + 1));
        var positions = _samplePositions;
        RasterizeQuads(context, primitive, minX, minY, maxX, maxY, (x, y) =>
        {
            var coverage = 0u;
            for (var s = 0; s < positions.Length; s++)
            {
                var px = x + positions[s].X;
                var py = y + positions[s].Y;
                bool inside;
                if (xMajor)
                {
                    var t = (px - p0.X) / dx;
                    inside = t >= 0 && t < 1 && Math.Abs(py - (p0.Y + (t * dy))) < 0.5;
                }
                else
                {
                    var t = (py - p0.Y) / dy;
                    inside = t >= 0 && t < 1 && Math.Abs(px - (p0.X + (t * dx))) < 0.5;
                }

                if (inside)
                {
                    coverage |= 1u << s;
                }
            }

            return coverage;
        });
    }

    private void DrawPoint(DrawContext context, ClipVertex vertex, uint primitiveIndex)
    {
        foreach (var plane in GetClipPlanes(context))
        {
            if (plane(vertex) < 0)
                return;
        }

        var point = Project(vertex);
        var primitive = new Primitive
        {
            Vertices = [point],
            Provoking = vertex.Varyings,
            Index = primitiveIndex,
            Weights = static (_, _) => [1],
        };

        // A square of 1 pixel centered on the point
        var (minX, minY, maxX, maxY) = GetDrawableArea();
        minX = Math.Max(minX, (int)Math.Floor(point.X - 0.5));
        minY = Math.Max(minY, (int)Math.Floor(point.Y - 0.5));
        maxX = Math.Min(maxX, (int)Math.Floor(point.X + 0.5));
        maxY = Math.Min(maxY, (int)Math.Floor(point.Y + 0.5));
        var positions = _samplePositions;
        RasterizeQuads(context, primitive, minX, minY, maxX, maxY, (x, y) =>
        {
            var coverage = 0u;
            for (var s = 0; s < positions.Length; s++)
            {
                var px = x + positions[s].X;
                var py = y + positions[s].Y;
                if (px >= point.X - 0.5 && px < point.X + 0.5 && py >= point.Y - 0.5 && py < point.Y + 0.5)
                {
                    coverage |= 1u << s;
                }
            }

            return coverage;
        });
    }
}
