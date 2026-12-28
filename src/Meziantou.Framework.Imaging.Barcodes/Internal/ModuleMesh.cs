namespace Meziantou.Framework.Imaging.Barcodes.Internal;

/// <summary>
/// The positions of the modules of a symbol on a surface of any shape: a crumpled label, a bent page. It grows from the
/// modules whose positions are known, such as the finder patterns and the timing patterns: each module is where the ones
/// already found around it put it, then moves to its center, that its sides next to modules of the other color give.
/// </summary>
internal static class ModuleMesh
{
    // The modules around one that give its position
    private const int Radius = 3;

    // The weight of the shape of the initial grid against the modules around one
    private const double SlopeRegularization = 1;

    /// <summary>Gets the position in the image of the points of the symbol, in modules.</summary>
    /// <param name="image">The image.</param>
    /// <param name="initial">The approximate centers of the modules, whose shape is used where the modules do not give another one.</param>
    /// <param name="isKnown">The modules whose initial position is accurate.</param>
    public static Func<double, double, PointD> CreateTransform(BinaryImage image, PointD[,] initial, bool[,] isKnown)
    {
        var centers = Grow(image, initial, isKnown);
        var height = centers.GetLength(0);
        var width = centers.GetLength(1);
        return (column, row) =>
        {
            // The edges of the symbol are half a module further than the centers
            var left = Math.Clamp((int)Math.Floor(column - 0.5), 0, width - 2);
            var top = Math.Clamp((int)Math.Floor(row - 0.5), 0, height - 2);
            var x = column - 0.5 - left;
            var y = row - 0.5 - top;
            var above = Add(Scale(centers[top, left], 1 - x), Scale(centers[top, left + 1], x));
            var below = Add(Scale(centers[top + 1, left], 1 - x), Scale(centers[top + 1, left + 1], x));
            return Add(Scale(above, 1 - y), Scale(below, y));
        };
    }

    // The centers of the modules, by row then column
    private static PointD[,] Grow(BinaryImage image, PointD[,] initial, bool[,] isKnown)
    {
        var height = initial.GetLength(0);
        var width = initial.GetLength(1);
        var offsets = new PointD[height, width];
        var isFound = (bool[,])isKnown.Clone();
        var isQueued = (bool[,])isKnown.Clone();
        var queue = new Queue<(int Row, int Column)>();
        for (var row = 0; row < height; row++)
        {
            for (var column = 0; column < width; column++)
            {
                if (isKnown[row, column])
                {
                    EnqueueNeighbors(row, column);
                }
            }
        }

        while (queue.TryDequeue(out var module))
        {
            offsets[module.Row, module.Column] = Measure(module.Row, module.Column, Fit(module.Row, module.Column));
            isFound[module.Row, module.Column] = true;
            EnqueueNeighbors(module.Row, module.Column);
        }

        // The modules found last were not there for the first ones. A position is measured to a pixel or so, a large part of a
        // small module: the one that the modules around it give is more accurate.
        var result = new PointD[height, width];
        for (var row = 0; row < height; row++)
        {
            for (var column = 0; column < width; column++)
            {
                result[row, column] = Add(initial[row, column], Fit(row, column).Offset);
            }
        }

        return result;

        void EnqueueNeighbors(int row, int column)
        {
            Enqueue(row - 1, column);
            Enqueue(row + 1, column);
            Enqueue(row, column - 1);
            Enqueue(row, column + 1);
        }

        void Enqueue(int row, int column)
        {
            if (row >= 0 && column >= 0 && row < height && column < width && !isQueued[row, column])
            {
                isQueued[row, column] = true;
                queue.Enqueue((row, column));
            }
        }

        // The offset of a module from its initial position, and its changes along a row and along a column: the plane that fits
        // the modules found around it (weighted least squares)
        (PointD Offset, PointD AlongRow, PointD AlongColumn) Fit(int row, int column)
        {
            var (s, sx, sy, sxx, sxy, syy) = (0d, 0d, 0d, SlopeRegularization, 0d, SlopeRegularization);
            var (t, tx, ty) = (default(PointD), default(PointD), default(PointD));
            for (var y = Math.Max(0, row - Radius); y <= Math.Min(height - 1, row + Radius); y++)
            {
                for (var x = Math.Max(0, column - Radius); x <= Math.Min(width - 1, column + Radius); x++)
                {
                    if (!isFound[y, x])
                        continue;

                    double dx = x - column;
                    double dy = y - row;
                    var weight = 1 / (1 + (dx * dx) + (dy * dy));
                    var value = Scale(offsets[y, x], weight);
                    s += weight;
                    sx += weight * dx;
                    sy += weight * dy;
                    sxx += weight * dx * dx;
                    sxy += weight * dx * dy;
                    syy += weight * dy * dy;
                    t = Add(t, value);
                    tx = Add(tx, Scale(value, dx));
                    ty = Add(ty, Scale(value, dy));
                }
            }

            var a = (sxx * syy) - (sxy * sxy);
            var b = (sxy * sy) - (sx * syy);
            var c = (sx * sxy) - (sxx * sy);
            var determinant = (s * a) + (sx * b) + (sy * c);
            var d = (s * syy) - (sy * sy);
            var e = (sx * sy) - (s * sxy);
            var f = (s * sxx) - (sx * sx);
            return (Combine(a, b, c), Combine(b, d, e), Combine(c, e, f));

            PointD Combine(double x, double y, double z)
            {
                return new PointD(((x * t.X) + (y * tx.X) + (z * ty.X)) / determinant, ((x * t.Y) + (y * tx.Y) + (z * ty.Y)) / determinant);
            }
        }

        PointD Measure(int row, int column, (PointD Offset, PointD AlongRow, PointD AlongColumn) fit)
        {
            var left = Math.Clamp(column, 0, width - 2);
            var top = Math.Clamp(row, 0, height - 2);
            var right = Add(Subtract(initial[row, left + 1], initial[row, left]), fit.AlongRow);
            var down = Add(Subtract(initial[top + 1, column], initial[top, column]), fit.AlongColumn);
            var center = Add(initial[row, column], fit.Offset);
            var isDark = image.IsDark(center);
            var alongRow = CurvedGrid.GetCenterOffset(image, center, right, isDark);
            var alongColumn = CurvedGrid.GetCenterOffset(image, center, down, isDark);
            return Add(fit.Offset, Add(Scale(right, alongRow), Scale(down, alongColumn)));
        }
    }

    private static PointD Add(PointD a, PointD b) => new(a.X + b.X, a.Y + b.Y);

    private static PointD Subtract(PointD a, PointD b) => new(a.X - b.X, a.Y - b.Y);

    private static PointD Scale(PointD point, double factor) => new(point.X * factor, point.Y * factor);
}
