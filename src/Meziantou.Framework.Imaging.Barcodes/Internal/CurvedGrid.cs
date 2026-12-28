namespace Meziantou.Framework.Imaging.Barcodes.Internal;

/// <summary>
/// The positions of the modules of a standard QR code that is not flat: a label on a bottle, a page of an open book. The
/// timing patterns, followed module by module from a finder pattern to the next one, give the curves of the row 6 and of
/// the column 6. Every other module is where a flat symbol would have it, moved as the modules of these two lines in its
/// column and its row are, then as the alignment patterns around it are.
/// </summary>
internal sealed class CurvedGrid
{
    // The row and the column of the timing patterns
    private const int TimingLine = 6;
    private const int FinderSize = 7;

    private readonly Homography _plane;
    private readonly PointD[] _rowOffsets;
    private readonly PointD[] _columnOffsets;
    private readonly List<int> _nodePositions;

    // The offsets of the alignment patterns from their position on the curves, by row then column of the lattice
    private readonly PointD[,] _nodeOffsets;

    private CurvedGrid(Homography plane, PointD[] timingRow, PointD[] timingColumn, List<int> nodePositions)
    {
        _plane = plane;
        _rowOffsets = new PointD[timingRow.Length];
        _columnOffsets = new PointD[timingColumn.Length];
        for (var i = 0; i < timingRow.Length; i++)
        {
            _rowOffsets[i] = Subtract(timingRow[i], plane.Transform(i + 0.5, TimingLine + 0.5));
            _columnOffsets[i] = Subtract(timingColumn[i], plane.Transform(TimingLine + 0.5, i + 0.5));
        }

        _nodePositions = nodePositions;
        _nodeOffsets = new PointD[nodePositions.Count, nodePositions.Count];
    }

    /// <summary>Gets the position in the image of a point of the symbol, in modules.</summary>
    public PointD Transform(double column, double row)
    {
        return Add(GetPointOnCurves(column, row), InterpolateNodes(column - 0.5, row - 0.5));
    }

    /// <summary>
    /// Follows a timing pattern, and gets the centers of the modules of its line from one edge of the symbol to the other, or
    /// <see langword="null"/> when the modules do not alternate, or do not lead to the second finder pattern.
    /// </summary>
    /// <param name="image">The image.</param>
    /// <param name="first">The corners of the top-left finder pattern: top-left, top-right, bottom-right, bottom-left. For the timing column, the corners of the transposed symbol.</param>
    /// <param name="second">The corners of the finder pattern at the end of the timing pattern, in the same order.</param>
    /// <param name="size">The number of modules of a side of the symbol.</param>
    public static PointD[]? FollowTimingPattern(BinaryImage image, PointD[] first, PointD[] second, int size)
    {
        // The modules whose positions give the direction of the next ones: many of them are more accurate, a few of them follow
        // the wrinkles
        return FollowTimingPattern(image, first, second, size, window: 8) ?? FollowTimingPattern(image, first, second, size, window: 3);
    }

    private static PointD[]? FollowTimingPattern(BinaryImage image, PointD[] first, PointD[] second, int size, int window)
    {
        if (CreateFinderTransform(first) is not { } start || CreateFinderTransform(second) is not { } end)
            return null;

        var positions = new PointD[size];
        for (var i = 0; i < FinderSize; i++)
        {
            positions[i] = start.Transform(i + 0.5, TimingLine + 0.5);
            positions[size - FinderSize + i] = end.Transform(i + 0.5, TimingLine + 0.5);
        }

        var last = size - FinderSize;
        var startAcross = Subtract(start.Transform(FinderSize, FinderSize), start.Transform(FinderSize, FinderSize - 1));
        var endAcross = Subtract(end.Transform(0, FinderSize), end.Transform(0, FinderSize - 1));
        var misses = 0;
        for (var i = FinderSize; i <= last; i++)
        {
            var from = Math.Max(0, i - 1 - window);
            var step = GetSlope(positions.AsSpan(from, i - from));
            var predicted = Add(positions[i - 1], step);
            if (i == last)
            {
                // The first module of the second finder pattern
                var error = predicted.DistanceTo(positions[i]);
                if (error > Math.Max(Length(step), Length(endAcross)))
                    return null;

                break;
            }

            // The timing pattern is dark at the even modules
            var isDark = i % 2 is 0;
            if (image.IsDark(predicted) == isDark)
            {
                // The direction across the line turns with it
                var across = Interpolate(startAcross, endAcross, (i - FinderSize) / (double)(last - FinderSize));
                predicted = Add(predicted, Add(Scale(step, GetCenterOffset(image, predicted, step, isDark)), Scale(across, GetCenterOffset(image, predicted, across, isDark))));
            }
            else if (++misses > 2 + ((i - FinderSize) / 6))
            {
                return null;
            }

            positions[i] = predicted;
        }

        return Smooth(positions);
    }

    /// <summary>Creates the grid of a symbol from its timing patterns, and moves it to its alignment patterns.</summary>
    /// <param name="plane">The transform of the symbol if it were flat.</param>
    /// <param name="timingRow">The centers of the modules of the row 6.</param>
    /// <param name="timingColumn">The centers of the modules of the column 6.</param>
    /// <param name="alignmentPositions">The rows and columns of the centers of the alignment patterns, empty when there are none.</param>
    /// <param name="findPattern">Finds an alignment pattern from its expected center, the vectors of a module along a row and along a column, and the distance to search, in modules.</param>
    public static CurvedGrid Create(Homography plane, PointD[] timingRow, PointD[] timingColumn, List<int> alignmentPositions, Func<PointD, PointD, PointD, int, PointD?> findPattern)
    {
        var grid = new CurvedGrid(plane, timingRow, timingColumn, alignmentPositions);
        var count = alignmentPositions.Count;
        for (var row = 0; row < count; row++)
        {
            for (var column = 0; column < count; column++)
            {
                // There are none where the finder patterns are, which are on the curves
                if ((row is 0 && (column is 0 || column == count - 1)) || (column is 0 && row == count - 1))
                    continue;

                // The offsets change little from a pattern to the next one
                var expected = (row, column) switch
                {
                    (0, _) => grid._nodeOffsets[0, column - 1],
                    (_, 0) => grid._nodeOffsets[row - 1, 0],
                    _ => Scale(Add(grid._nodeOffsets[row - 1, column], grid._nodeOffsets[row, column - 1]), 0.5),
                };
                var x = alignmentPositions[column] + 0.5;
                var y = alignmentPositions[row] + 0.5;

                // The node itself does not have an offset yet
                var onCurves = grid.GetPointOnCurves(x, y);
                var right = Subtract(grid.GetPointOnCurves(x + 1, y), onCurves);
                var down = Subtract(grid.GetPointOnCurves(x, y + 1), onCurves);
                var found = findPattern(Add(onCurves, expected), right, down, count is 2 ? 4 : 2);
                grid._nodeOffsets[row, column] = found is { } center ? Subtract(center, onCurves) : expected;
            }
        }

        return grid;
    }

    private PointD GetPointOnCurves(double column, double row)
    {
        // Both curves have the offset of the module where they cross
        var offset = Subtract(Add(Interpolate(_rowOffsets, column - 0.5), Interpolate(_columnOffsets, row - 0.5)), _rowOffsets[TimingLine]);
        return Add(_plane.Transform(column, row), offset);
    }

    private static Homography? CreateFinderTransform(PointD[] corners)
    {
        return Homography.Create([new(0, 0), new(FinderSize, 0), new(FinderSize, FinderSize), new(0, FinderSize)], corners);
    }

    // How far the center of a module is from a point of it along a direction, in lengths of the direction. A side of the
    // module shows only when the next module is of the other color: the other sides are ignored.
    public static double GetCenterOffset(BinaryImage image, PointD point, PointD direction, bool isDark)
    {
        var after = GetEdgeDistance(image, point, direction, isDark);
        var before = GetEdgeDistance(image, point, new PointD(-direction.X, -direction.Y), isDark);
        return (before, after) switch
        {
            ({ } b, { } a) => (a - b) / 2,
            (null, { } a) => a - 0.5,
            ({ } b, null) => 0.5 - b,
            _ => 0,
        };
    }

    private static double? GetEdgeDistance(BinaryImage image, PointD point, PointD direction, bool isDark)
    {
        const double Step = 1 / 16d;
        for (var distance = Step; distance <= 1; distance += Step)
        {
            if (image.IsDark(point.X + (direction.X * distance), point.Y + (direction.Y * distance)) != isDark)
                return distance - (Step / 2);
        }

        return null;
    }

    // The mean change from a position to the next one (least squares)
    private static PointD GetSlope(ReadOnlySpan<PointD> positions)
    {
        var middle = (positions.Length - 1) / 2d;
        var (x, y, total) = (0d, 0d, 0d);
        for (var i = 0; i < positions.Length; i++)
        {
            x += (i - middle) * positions[i].X;
            y += (i - middle) * positions[i].Y;
            total += (i - middle) * (i - middle);
        }

        return new PointD(x / total, y / total);
    }

    // The position of a module is measured to a pixel or so, a large part of a small module: the mean of the modules around
    // it is more accurate, and the curve is nearly straight at this scale
    private static PointD[] Smooth(PointD[] positions)
    {
        const int Radius = 2;
        var result = new PointD[positions.Length];
        for (var i = 0; i < positions.Length; i++)
        {
            var radius = Math.Min(Radius, Math.Min(i, positions.Length - 1 - i));
            var sum = default(PointD);
            for (var k = i - radius; k <= i + radius; k++)
            {
                sum = Add(sum, positions[k]);
            }

            result[i] = Scale(sum, 1d / ((2 * radius) + 1));
        }

        return result;
    }

    private static PointD Interpolate(PointD[] offsets, double position)
    {
        var index = Math.Clamp((int)Math.Floor(position), 0, offsets.Length - 2);
        return Interpolate(offsets[index], offsets[index + 1], position - index);
    }

    private PointD InterpolateNodes(double column, double row)
    {
        if (_nodePositions.Count < 2)
            return default;

        // The cell of the lattice, or the nearest one for the modules around the lattice
        var (left, x) = GetCell(column);
        var (top, y) = GetCell(row);
        return Interpolate(
            Interpolate(_nodeOffsets[top, left], _nodeOffsets[top, left + 1], x),
            Interpolate(_nodeOffsets[top + 1, left], _nodeOffsets[top + 1, left + 1], x),
            y);

        (int Index, double Position) GetCell(double position)
        {
            var index = 0;
            while (index < _nodePositions.Count - 2 && position > _nodePositions[index + 1])
            {
                index++;
            }

            return (index, (position - _nodePositions[index]) / (_nodePositions[index + 1] - _nodePositions[index]));
        }
    }

    private static PointD Interpolate(PointD from, PointD to, double position) => Add(from, Scale(Subtract(to, from), position));

    private static PointD Add(PointD a, PointD b) => new(a.X + b.X, a.Y + b.Y);

    private static PointD Subtract(PointD a, PointD b) => new(a.X - b.X, a.Y - b.Y);

    private static PointD Scale(PointD point, double factor) => new(point.X * factor, point.Y * factor);

    private static double Length(PointD vector) => Math.Sqrt((vector.X * vector.X) + (vector.Y * vector.Y));
}
