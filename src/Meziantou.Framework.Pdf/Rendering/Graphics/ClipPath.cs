using Meziantou.Framework.Imaging;
using Meziantou.Framework.Imaging.Drawing;

namespace Meziantou.Framework.Pdf.Rendering.Graphics;

/// <summary>A clipping path in device space, and the paths that clipped before it (ISO 32000-2, 8.5.4): the clipping region is their intersection.</summary>
internal sealed record ClipPath(VectorPath Path, FillRule FillRule, ClipPath? Previous)
{
    // The difference, in pixels, between two coordinates the rounding of a matrix makes different
    private const double Tolerance = 1e-7;

    public int Depth { get; } = (Previous?.Depth ?? 0) + 1;

    /// <summary>Gets the rectangle the path is, when its sides are those of the device, or <see langword="null"/>.</summary>
    public RectangleD? Rectangle { get; } = GetRectangle(Path);

    /// <summary>Gets the rectangle a path is, when it is one whose sides are horizontal and vertical, or <see langword="null"/>.</summary>
    private static RectangleD? GetRectangle(VectorPath path)
    {
        Span<PointD> points = stackalloc PointD[5];
        var count = 0;
        var isClosed = false;
        foreach (var segment in path.EnumerateSegments())
        {
            if (segment.Kind == PathSegmentKind.Close && count >= 4 && !isClosed)
            {
                isClosed = true;
                continue;
            }

            if (isClosed || count == points.Length || segment.Kind != (count == 0 ? PathSegmentKind.MoveTo : PathSegmentKind.LineTo))
                return null;

            points[count++] = segment.Point;
        }

        // A fifth point goes back to the first one
        if (count < 4 || (count == 5 && !(AreEqual(points[4].X, points[0].X) && AreEqual(points[4].Y, points[0].Y))))
            return null;

        var startsHorizontally = AreEqual(points[0].Y, points[1].Y) && AreEqual(points[1].X, points[2].X) && AreEqual(points[2].Y, points[3].Y) && AreEqual(points[3].X, points[0].X);
        var startsVertically = AreEqual(points[0].X, points[1].X) && AreEqual(points[1].Y, points[2].Y) && AreEqual(points[2].X, points[3].X) && AreEqual(points[3].Y, points[0].Y);
        return startsHorizontally || startsVertically ? path.Bounds : null;
    }

    private static bool AreEqual(double left, double right) => Math.Abs(left - right) <= Tolerance;
}
