using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Css.Layout;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the float areas made of polygons (see <c>PolygonShape</c>): the extent of a polygon with a margin is the one of the
/// points within the margin of its edges, found by a search along each edge, and the extent of a polygon without margin does not
/// change before the position that the shape gives.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int FloatShapesMaxLength = 64;

    [FuzzTarget("webplatform-float-shapes")]
    [FuzzSeedSource(nameof(GetFloatShapesSeeds))]
    public static void FloatShapesTarget(ReadOnlySpan<byte> data)
    {
        const int HeaderLength = 3;
        const int MinVertexCount = 1;
        if (data.Length < HeaderLength + (MinVertexCount * 2))
            return;

        if (data.Length > FloatShapesMaxLength)
        {
            data = data[..FloatShapesMaxLength];
        }

        // The margin and the band, in quarters of px, then the vertices, in px
        var margin = 0.25 + (data[0] / 4d);
        var blockStart = (sbyte)data[1] / 4d;
        var blockEnd = blockStart + (data[2] / 4d);
        var vertices = new (double X, double Y)[(data.Length - HeaderLength) / 2];
        for (var i = 0; i < vertices.Length; i++)
        {
            vertices[i] = ((sbyte)data[HeaderLength + (i * 2)], (sbyte)data[HeaderLength + (i * 2) + 1] / 2d);
        }

        var expectedLeft = double.PositiveInfinity;
        var expectedRight = double.NegativeInfinity;
        for (var i = 0; i < vertices.Length; i++)
        {
            Search(vertices[i], vertices[(i + 1) % vertices.Length]);
        }

        var isInBand = new PolygonShape([vertices], margin).TryGetLineExtent(blockStart, blockEnd, out var left, out var right);
        FuzzAssert.Equal(expectedRight >= expectedLeft, isInBand, "Whether the area is in the band");
        if (isInBand)
        {
            FuzzAssert.True(Math.Abs(left - expectedLeft) < 1e-3, $"The line-left edge is {left} instead of {expectedLeft}");
            FuzzAssert.True(Math.Abs(right - expectedRight) < 1e-3, $"The line-right edge is {right} instead of {expectedRight}");
        }

        var polygon = new PolygonShape([vertices], margin: 0);
        if (polygon.TryGetLineExtent(blockStart, blockStart, out left, out right))
        {
            var end = polygon.GetConstantExtentEnd(blockStart);
            FuzzAssert.True(end >= blockStart, "The extent is constant up to a position below");
            for (var i = 1; i < 4 && end > blockStart; i++)
            {
                FuzzAssert.True(polygon.TryGetLineExtent(blockStart + ((end - blockStart) * i / 4), blockStart + ((end - blockStart) * i / 4), out var otherLeft, out var otherRight), "The area is at the positions of the same extent");
                FuzzAssert.Equal((left, right), (otherLeft, otherRight), "The extent of the area at the positions of the same extent");
            }
        }

        void Search((double X, double Y) p, (double X, double Y) q)
        {
            // The part of the edge within the margin of the band
            var from = 0d;
            var to = 1d;
            if (p.Y == q.Y)
            {
                if (p.Y <= blockStart - margin || p.Y >= blockEnd + margin)
                    return;
            }
            else
            {
                var start = (blockStart - margin - p.Y) / (q.Y - p.Y);
                var end = (blockEnd + margin - p.Y) / (q.Y - p.Y);
                from = Math.Max(from, Math.Min(start, end));
                to = Math.Min(to, Math.Max(start, end));
                if (from >= to)
                    return;
            }

            expectedRight = Math.Max(expectedRight, Maximize(1));
            expectedLeft = Math.Min(expectedLeft, -Maximize(-1));

            // (the position is a concave function along the edge)
            double Maximize(int side)
            {
                var (a, b) = (from, to);
                for (var i = 0; i < 100; i++)
                {
                    var third = (b - a) / 3;
                    if (GetPosition(side, a + third) < GetPosition(side, b - third))
                    {
                        a += third;
                    }
                    else
                    {
                        b -= third;
                    }
                }

                return Math.Max(GetPosition(side, (a + b) / 2), Math.Max(GetPosition(side, from), GetPosition(side, to)));
            }

            double GetPosition(int side, double t)
            {
                var y = p.Y + ((q.Y - p.Y) * t);
                var distance = Math.Max(0, Math.Max(blockStart - y, y - blockEnd));
                return (side * (p.X + ((q.X - p.X) * t))) + Math.Sqrt(Math.Max(0, (margin * margin) - (distance * distance)));
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetFloatShapesSeeds()
    {
        // The margin, the band, then a rectangle, a triangle, a horizontal edge and a single point
        yield return ("float-shapes-rectangle", [20, 10, 40, 0, 0, 60, 0, 60, 60, 0, 60]);
        yield return ("float-shapes-triangle", [60, 200, 8, 0, 0, 100, 50, 0, 100]);
        yield return ("float-shapes-edge", [40, 30, 0, 236, 20, 20, 20]);
        yield return ("float-shapes-point", [12, 5, 3, 7, 7]);
    }
}
