using System.Buffers;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Imaging.Barcodes.Internal;

/// <summary>
/// The positions of the modules of a symbol on a surface of any shape: a crumpled label, a bent page. It grows from the
/// modules whose positions are known, such as the finder patterns and the timing patterns: each module is where the ones
/// already found around it put it, then moves to its center, that its sides next to modules of the other color give.
/// </summary>
internal sealed class ModuleMesh : IDisposable
{
    // The modules around one that give its position
    private const int Radius = 3;
    private const int Diameter = (2 * Radius) + 1;

    // The weight of the shape of the initial grid against the modules around one
    private const double SlopeRegularization = 1;

    // For each module of the square around one: its weight w, then w and w*x, w*y and w*x*x, w*x*y and w*y*y
    private static readonly double[] Weights = CreateWeights();
    private static readonly Vector128<double>[] Moments = CreateMoments();

    // The modules by row then column, with a border that is never found, so the modules around one are always in the arrays
    private readonly int _height;
    private readonly int _width;
    private readonly int _stride;
    private readonly PointD[] _centers;
    private readonly Vector128<double>[] _offsets;
    private readonly bool[] _isFound;

    /// <summary>Initializes a new instance of the <see cref="ModuleMesh"/> class: the center of each module must then be set.</summary>
    public ModuleMesh(int height, int width)
    {
        _height = height;
        _width = width;
        _stride = width + (2 * Radius);
        var length = _stride * (height + (2 * Radius));
        _centers = ArrayPool<PointD>.Shared.Rent(length);
        _offsets = ArrayPool<Vector128<double>>.Shared.Rent(length);
        _isFound = ArrayPool<bool>.Shared.Rent(length);
        _offsets.AsSpan(0, length).Clear();
        _isFound.AsSpan(0, length).Clear();
    }

    public void Dispose()
    {
        ArrayPool<PointD>.Shared.Return(_centers);
        ArrayPool<Vector128<double>>.Shared.Return(_offsets);
        ArrayPool<bool>.Shared.Return(_isFound);
    }

    /// <summary>Sets the center of a module.</summary>
    /// <param name="row">The row of the module.</param>
    /// <param name="column">The column of the module.</param>
    /// <param name="center">The center in the image. When it is approximate, the shape of the grid is used where the modules do not give another one.</param>
    /// <param name="isKnown">Whether the center is accurate.</param>
    public void SetCenter(int row, int column, PointD center, bool isKnown)
    {
        var index = GetIndex(row, column);
        _centers[index] = center;
        _isFound[index] = isKnown;
    }

    /// <summary>Gets the position in the image of a point of the symbol, in modules.</summary>
    public PointD Transform(double column, double row)
    {
        // The edges of the symbol are half a module further than the centers
        var left = Math.Clamp((int)Math.Floor(column - 0.5), 0, _width - 2);
        var top = Math.Clamp((int)Math.Floor(row - 0.5), 0, _height - 2);
        var x = column - 0.5 - left;
        var y = row - 0.5 - top;
        var index = GetIndex(top, left);
        var above = Add(Scale(_centers[index], 1 - x), Scale(_centers[index + 1], x));
        var below = Add(Scale(_centers[index + _stride], 1 - x), Scale(_centers[index + _stride + 1], x));
        return Add(Scale(above, 1 - y), Scale(below, y));
    }

    /// <summary>Finds the centers of the modules in an image, from the known ones.</summary>
    public void Grow(BinaryImage image)
    {
        // Each module is queued once
        var length = _stride * (_height + (2 * Radius));
        var queue = ArrayPool<int>.Shared.Rent(length);
        var isQueued = ArrayPool<bool>.Shared.Rent(length);
        var count = 0;
        isQueued.AsSpan(0, length).Fill(true);
        for (var row = 0; row < _height; row++)
        {
            _isFound.AsSpan(GetIndex(row, 0), _width).CopyTo(isQueued.AsSpan(GetIndex(row, 0)));
        }

        for (var row = 0; row < _height; row++)
        {
            for (var column = 0; column < _width; column++)
            {
                if (_isFound[GetIndex(row, column)])
                {
                    EnqueueNeighbors(GetIndex(row, column));
                }
            }
        }

        for (var i = 0; i < count; i++)
        {
            var index = queue[i];
            _offsets[index] = Measure(image, index);
            _isFound[index] = true;
            EnqueueNeighbors(index);
        }

        ArrayPool<int>.Shared.Return(queue);
        ArrayPool<bool>.Shared.Return(isQueued);

        // The modules found last were not there for the first ones. A position is measured to a pixel or so, a large part of a
        // small module: the one that the modules around it give is more accurate.
        for (var row = 0; row < _height; row++)
        {
            for (var column = 0; column < _width; column++)
            {
                var index = GetIndex(row, column);
                _centers[index] = Add(_centers[index], ToPoint(Fit(index).Offset));
            }
        }

        void EnqueueNeighbors(int index)
        {
            Enqueue(index - _stride);
            Enqueue(index + _stride);
            Enqueue(index - 1);
            Enqueue(index + 1);
        }

        void Enqueue(int index)
        {
            if (!isQueued[index])
            {
                isQueued[index] = true;
                queue[count++] = index;
            }
        }
    }

    // The offset of a module from its initial position, and its changes along a row and along a column: the plane that fits
    // the modules found around it (weighted least squares)
    private (Vector128<double> Offset, Vector128<double> AlongRow, Vector128<double> AlongColumn) Fit(int index)
    {
        var moments0 = Vector128<double>.Zero;
        var moments1 = Vector128.Create(0, SlopeRegularization);
        var moments2 = Vector128.Create(0, SlopeRegularization);
        var (t, tx, ty) = (Vector128<double>.Zero, Vector128<double>.Zero, Vector128<double>.Zero);
        for (var y = 0; y < Diameter; y++)
        {
            var start = index + ((y - Radius) * _stride) - Radius;
            var isFound = _isFound.AsSpan(start, Diameter);
            var offsets = _offsets.AsSpan(start, Diameter);
            var weights = Weights.AsSpan(y * Diameter, Diameter);
            var moments = Moments.AsSpan(y * Diameter * 3, Diameter * 3);
            for (var x = 0; x < isFound.Length; x++)
            {
                if (!isFound[x])
                    continue;

                var value = offsets[x] * weights[x];
                moments0 += moments[3 * x];
                moments1 += moments[(3 * x) + 1];
                moments2 += moments[(3 * x) + 2];
                t += value;
                tx += value * (x - Radius);
                ty += value * (y - Radius);
            }
        }

        var (s, sx) = (moments0.GetElement(0), moments0.GetElement(1));
        var (sy, sxx) = (moments1.GetElement(0), moments1.GetElement(1));
        var (sxy, syy) = (moments2.GetElement(0), moments2.GetElement(1));
        var a = (sxx * syy) - (sxy * sxy);
        var b = (sxy * sy) - (sx * syy);
        var c = (sx * sxy) - (sxx * sy);
        var determinant = Vector128.Create((s * a) + (sx * b) + (sy * c));
        var d = (s * syy) - (sy * sy);
        var e = (sx * sy) - (s * sxy);
        var f = (s * sxx) - (sx * sx);
        return (((t * a) + (tx * b) + (ty * c)) / determinant, ((t * b) + (tx * d) + (ty * e)) / determinant, ((t * c) + (tx * e) + (ty * f)) / determinant);
    }

    private Vector128<double> Measure(BinaryImage image, int index)
    {
        var fit = Fit(index);
        var (row, column) = Math.DivRem(index, _stride);
        var left = column - Radius == _width - 1 ? index - 1 : index;
        var top = row - Radius == _height - 1 ? index - _stride : index;
        var right = Add(Subtract(_centers[left + 1], _centers[left]), ToPoint(fit.AlongRow));
        var down = Add(Subtract(_centers[top + _stride], _centers[top]), ToPoint(fit.AlongColumn));
        var center = Add(_centers[index], ToPoint(fit.Offset));
        var isDark = image.IsDark(center);
        var alongRow = CurvedGrid.GetCenterOffset(image, center, right, isDark);
        var alongColumn = CurvedGrid.GetCenterOffset(image, center, down, isDark);
        var move = Add(Scale(right, alongRow), Scale(down, alongColumn));
        return fit.Offset + Vector128.Create(move.X, move.Y);
    }

    private int GetIndex(int row, int column) => ((row + Radius) * _stride) + column + Radius;

    private static double[] CreateWeights()
    {
        var weights = new double[Diameter * Diameter];
        for (var i = 0; i < weights.Length; i++)
        {
            double dx = (i % Diameter) - Radius;
            double dy = (i / Diameter) - Radius;
            weights[i] = 1 / (1 + (dx * dx) + (dy * dy));
        }

        return weights;
    }

    private static Vector128<double>[] CreateMoments()
    {
        var weights = CreateWeights();
        var moments = new Vector128<double>[weights.Length * 3];
        for (var i = 0; i < weights.Length; i++)
        {
            double dx = (i % Diameter) - Radius;
            double dy = (i / Diameter) - Radius;
            moments[3 * i] = Vector128.Create(weights[i], weights[i] * dx);
            moments[(3 * i) + 1] = Vector128.Create(weights[i] * dy, weights[i] * dx * dx);
            moments[(3 * i) + 2] = Vector128.Create(weights[i] * dx * dy, weights[i] * dy * dy);
        }

        return moments;
    }

    private static PointD ToPoint(Vector128<double> vector) => new(vector.GetElement(0), vector.GetElement(1));

    private static PointD Add(PointD a, PointD b) => new(a.X + b.X, a.Y + b.Y);

    private static PointD Subtract(PointD a, PointD b) => new(a.X - b.X, a.Y - b.Y);

    private static PointD Scale(PointD point, double factor) => new(point.X * factor, point.Y * factor);
}
