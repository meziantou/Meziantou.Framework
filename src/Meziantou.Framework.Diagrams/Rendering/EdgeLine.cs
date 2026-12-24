using System.Runtime.InteropServices;
using Meziantou.Framework.Diagrams.Layout;

namespace Meziantou.Framework.Diagrams.Rendering;

/// <summary>The line of an edge: its path, which stops at the base of the markers, and where the line arrives from at each end.</summary>
/// <param name="Path">The path.</param>
/// <param name="StartFrom">A point behind the marker of the start, in the direction of the line.</param>
/// <param name="EndFrom">A point behind the marker of the end, in the direction of the line.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct EdgeLine(PathData Path, LayoutPoint StartFrom, LayoutPoint EndFrom)
{
    /// <summary>Creates the line through at least two distinct points.</summary>
    /// <param name="points">The points; the first and the last ones are the tips of the markers.</param>
    /// <param name="curve">The curve.</param>
    /// <param name="startSetback">The distance between the start of the edge and the start of the line.</param>
    /// <param name="endSetback">The distance between the end of the line and the end of the edge.</param>
    public static EdgeLine Create(IReadOnlyList<LayoutPoint> points, EdgeCurve curve, double startSetback, double endSetback)
    {
        var line = new List<LayoutPoint>(points);
        if (curve is EdgeCurve.Basis or EdgeCurve.Linear)
        {
            // These curves arrive along the first and the last segments
            if (startSetback > 0 && Geometry.Distance(line[0], line[1]) > startSetback)
            {
                line[0] = Geometry.MoveToward(line[0], line[1], startSetback);
            }

            if (endSetback > 0 && Geometry.Distance(line[^1], line[^2]) > endSetback)
            {
                line[^1] = Geometry.MoveToward(line[^1], line[^2], endSetback);
            }

            return new EdgeLine(Curves.Build(line, curve), points[1], points[^2]);
        }

        // The other curves arrive in a direction that depends on their ends: the line goes back along its own direction. The
        // direction changes a little when the end moves, except for the steps and the bumps, so it is computed again until it is
        // the one of the line that is drawn.
        const int MaxIterations = 16;
        var path = Curves.Build(line, curve);
        var (start, end) = GetDirections(path);
        for (var i = 0; i < MaxIterations; i++)
        {
            line[0] = new LayoutPoint(points[0].X + (start.X * startSetback), points[0].Y + (start.Y * startSetback));
            line[^1] = new LayoutPoint(points[^1].X + (end.X * endSetback), points[^1].Y + (end.Y * endSetback));
            path = Curves.Build(line, curve);
            var (newStart, newEnd) = GetDirections(path);

            // An end closer to its neighbor than the setback turns back: the line then goes to the tip, under the marker
            var turnsBack = false;
            if (startSetback > 0 && Dot(start, newStart) < 0.5)
            {
                startSetback = 0;
                newStart = start;
                turnsBack = true;
            }

            if (endSetback > 0 && Dot(end, newEnd) < 0.5)
            {
                endSetback = 0;
                newEnd = end;
                turnsBack = true;
            }

            var converged = !turnsBack && Geometry.Distance(start, newStart) < 1e-6 && Geometry.Distance(end, newEnd) < 1e-6;
            (start, end) = (newStart, newEnd);
            if (converged)
                break;
        }

        return new EdgeLine(path, new LayoutPoint(points[0].X + start.X, points[0].Y + start.Y), new LayoutPoint(points[^1].X + end.X, points[^1].Y + end.Y));

        static double Dot(LayoutPoint a, LayoutPoint b) => (a.X * b.X) + (a.Y * b.Y);
    }

    /// <summary>Returns the unit vectors from the start and from the end of a path toward its inside, along its tangents.</summary>
    internal static (LayoutPoint Start, LayoutPoint End) GetDirections(PathData path)
    {
        // The control points of the curves are on the tangents: the first one that is not on the end gives the direction
        var points = new List<LayoutPoint>();
        foreach (var command in path.Commands)
        {
            if (command.Kind is PathCommandKind.CubicTo)
            {
                points.Add(new(command.X1, command.Y1));
                points.Add(new(command.X2, command.Y2));
            }

            points.Add(new(command.X, command.Y));
        }

        return (Direction(points), Direction([.. Enumerable.Reverse(points)]));

        static LayoutPoint Direction(List<LayoutPoint> points)
        {
            foreach (var point in points)
            {
                var length = Geometry.Distance(points[0], point);
                if (length > 1e-6)
                    return new LayoutPoint((point.X - points[0].X) / length, (point.Y - points[0].Y) / length);
            }

            return default;
        }
    }
}
