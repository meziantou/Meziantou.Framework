using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Imaging.Barcodes.Internal;

/// <summary>
/// A projective transform from the coordinates of the modules of a symbol to the coordinates of the image, from 4 pairs of
/// points (or an affine transform from 3 pairs). A value: the locators create one for each size and position they try.
/// </summary>
[StructLayout(LayoutKind.Auto)]
internal readonly struct Homography
{
    // x = (a u + b v + c) / (g u + h v + 1), y = (d u + e v + f) / (g u + h v + 1)
    private readonly double _a;
    private readonly double _b;
    private readonly double _c;
    private readonly double _d;
    private readonly double _e;
    private readonly double _f;
    private readonly double _g;
    private readonly double _h;

    private Homography(ReadOnlySpan<double> coefficients)
    {
        _a = coefficients[0];
        _b = coefficients[1];
        _c = coefficients[2];
        _d = coefficients[3];
        _e = coefficients[4];
        _f = coefficients[5];
        _g = coefficients[6];
        _h = coefficients[7];
    }

    public PointD Transform(double u, double v)
    {
        var w = (_g * u) + (_h * v) + 1;
        return new PointD(((_a * u) + (_b * v) + _c) / w, ((_d * u) + (_e * v) + _f) / w);
    }

    /// <summary>Gets whether the points from (0, 0) to a width and a height are inside an image, with a margin of a pixel.</summary>
    public bool IsInside(double width, double height, int imageWidth, int imageHeight)
    {
        // The image of a rectangle is the convex hull of the ones of its corners when none is behind the camera
        return IsCornerInside(this, 0, 0) && IsCornerInside(this, width, 0) && IsCornerInside(this, 0, height) && IsCornerInside(this, width, height);

        bool IsCornerInside(in Homography transform, double u, double v)
        {
            const double MinimumDepth = 1e-6;
            var (x, y) = transform.Transform(u, v);
            return (transform._g * u) + (transform._h * v) + 1 > MinimumDepth && x >= 1 && y >= 1 && x < imageWidth - 1 && y < imageHeight - 1;
        }
    }

    /// <summary>
    /// Gets the index, in the pixels of an image, of the one under each point (0.5, v), (1.5, v), ... The points must be inside the
    /// image. The coordinates are the ones of <see cref="Transform"/>.
    /// </summary>
    public void GetPixelIndexes(double v, int imageWidth, Span<int> indexes)
    {
        var i = 0;
        if (Vector128.IsHardwareAccelerated)
        {
            // The indexes are integers below 2^31: they are the lowest bits of their sum with 2^52
            var offset = Vector256.Create(4503599627370496.0);
            var stride = Vector256.Create((double)imageWidth);
            var u = Vector256.Create(0.5, 1.5, 2.5, 3.5);
            for (; i <= indexes.Length - Vector256<double>.Count; i += Vector256<double>.Count)
            {
                var w = (u * _g) + Vector256.Create(_h * v) + Vector256<double>.One;
                var x = Vector256.Floor(((u * _a) + Vector256.Create(_b * v) + Vector256.Create(_c)) / w);
                var y = Vector256.Floor(((u * _d) + Vector256.Create(_e * v) + Vector256.Create(_f)) / w);
                var index = ((y * stride) + x + offset).AsInt64();
                Vector256.Narrow(index, index).GetLower().CopyTo(indexes.Slice(i));
                u += Vector256.Create((double)Vector256<double>.Count);
            }
        }

        for (; i < indexes.Length; i++)
        {
            var (x, y) = Transform(i + 0.5, v);
            indexes[i] = ((int)y * imageWidth) + (int)x;
        }
    }

    /// <summary>Gets the transform that maps the source points to the destination points, or <see langword="null"/> when they are degenerate.</summary>
    public static Homography? Create(ReadOnlySpan<PointD> source, ReadOnlySpan<PointD> destination)
    {
        var count = source.Length is 3 ? 6 : 8;
        var stride = count + 1;
        Span<double> matrix = stackalloc double[8 * 9];
        matrix = matrix[..(count * stride)];
        matrix.Clear();
        for (var i = 0; i < source.Length; i++)
        {
            var (u, v) = source[i];
            var (x, y) = destination[i];
            var row = 2 * i * stride;
            var next = row + stride;
            matrix[row] = u;
            matrix[row + 1] = v;
            matrix[row + 2] = 1;
            matrix[next + 3] = u;
            matrix[next + 4] = v;
            matrix[next + 5] = 1;
            if (count is 8)
            {
                matrix[row + 6] = -u * x;
                matrix[row + 7] = -v * x;
                matrix[next + 6] = -u * y;
                matrix[next + 7] = -v * y;
            }

            matrix[row + count] = x;
            matrix[next + count] = y;
        }

        Span<double> coefficients = stackalloc double[8];
        coefficients.Clear();
        if (!Solve(matrix, count, coefficients))
            return null;

        return new Homography(coefficients);
    }

    /// <summary>
    /// Gets the transform that best maps the source points to the destination points (least squares), or
    /// <see langword="null"/> when they are degenerate. Each set of points is normalized (centered, at a mean distance of
    /// √2 from the origin) so that the equations are well conditioned.
    /// </summary>
    public static Homography? Fit(ReadOnlySpan<PointD> source, ReadOnlySpan<PointD> destination)
    {
        if (source.Length < 4 || source.Length != destination.Length)
            return null;

        var (sourceScale, sourceX, sourceY) = GetNormalization(source);
        var (destinationScale, destinationX, destinationY) = GetNormalization(destination);

        // The normal equations of the 2 linear equations of each pair, h33 being 1
        Span<double> normal = stackalloc double[8 * 9];
        normal.Clear();
        Span<double> row = stackalloc double[9];
        for (var i = 0; i < source.Length; i++)
        {
            var u = (source[i].X - sourceX) * sourceScale;
            var v = (source[i].Y - sourceY) * sourceScale;
            var x = (destination[i].X - destinationX) * destinationScale;
            var y = (destination[i].Y - destinationY) * destinationScale;
            for (var equation = 0; equation < 2; equation++)
            {
                row.Clear();
                var target = equation is 0 ? x : y;
                var offset = equation * 3;
                row[offset] = u;
                row[offset + 1] = v;
                row[offset + 2] = 1;
                row[6] = -u * target;
                row[7] = -v * target;
                row[8] = target;
                for (var r = 0; r < 8; r++)
                {
                    for (var c = 0; c < 9; c++)
                    {
                        normal[(r * 9) + c] += row[r] * row[c];
                    }
                }
            }
        }

        Span<double> h = stackalloc double[8];
        if (!Solve(normal, 8, h))
            return null;

        // H = D^-1 * Hn * S, where S and D are the normalizations: x = (xn / ds) + dx
        ReadOnlySpan<double> hn = [h[0], h[1], h[2], h[3], h[4], h[5], h[6], h[7], 1];
        ReadOnlySpan<double> sMatrix = [sourceScale, 0, -sourceScale * sourceX, 0, sourceScale, -sourceScale * sourceY, 0, 0, 1];
        ReadOnlySpan<double> dInverse = [1 / destinationScale, 0, destinationX, 0, 1 / destinationScale, destinationY, 0, 0, 1];
        Span<double> normalized = stackalloc double[9];
        Span<double> result = stackalloc double[9];
        Multiply(hn, sMatrix, normalized);
        Multiply(dInverse, normalized, result);
        if (Math.Abs(result[8]) < 1e-12)
            return null;

        return new Homography([result[0] / result[8], result[1] / result[8], result[2] / result[8], result[3] / result[8], result[4] / result[8], result[5] / result[8], result[6] / result[8], result[7] / result[8]]);
    }

    private static (double Scale, double X, double Y) GetNormalization(ReadOnlySpan<PointD> points)
    {
        var x = 0d;
        var y = 0d;
        foreach (var point in points)
        {
            x += point.X;
            y += point.Y;
        }

        x /= points.Length;
        y /= points.Length;
        var distance = 0d;
        foreach (var point in points)
        {
            distance += Math.Sqrt(((point.X - x) * (point.X - x)) + ((point.Y - y) * (point.Y - y)));
        }

        distance /= points.Length;
        return (distance < 1e-12 ? 1 : Math.Sqrt(2) / distance, x, y);
    }

    private static void Multiply(ReadOnlySpan<double> a, ReadOnlySpan<double> b, Span<double> result)
    {
        result.Clear();
        for (var r = 0; r < 3; r++)
        {
            for (var c = 0; c < 3; c++)
            {
                for (var k = 0; k < 3; k++)
                {
                    result[(r * 3) + c] += a[(r * 3) + k] * b[(k * 3) + c];
                }
            }
        }
    }

    // Gaussian elimination with partial pivoting of an augmented matrix of `count` equations, stored by rows
    private static bool Solve(Span<double> matrix, int count, Span<double> solution)
    {
        var stride = count + 1;
        for (var column = 0; column < count; column++)
        {
            var pivot = column;
            for (var row = column + 1; row < count; row++)
            {
                if (Math.Abs(matrix[(row * stride) + column]) > Math.Abs(matrix[(pivot * stride) + column]))
                {
                    pivot = row;
                }
            }

            if (Math.Abs(matrix[(pivot * stride) + column]) < 1e-12)
                return false;

            var columnRow = matrix.Slice(column * stride, stride);
            if (pivot != column)
            {
                var pivotRow = matrix.Slice(pivot * stride, stride);
                for (var k = 0; k <= count; k++)
                {
                    (columnRow[k], pivotRow[k]) = (pivotRow[k], columnRow[k]);
                }
            }

            for (var row = 0; row < count; row++)
            {
                if (row == column)
                    continue;

                var current = matrix.Slice(row * stride, stride);
                var factor = current[column] / columnRow[column];

                // The equations of the abscissas and of the ordinates share few unknowns
                if (factor is 0)
                    continue;

                for (var k = column; k <= count; k++)
                {
                    current[k] -= factor * columnRow[k];
                }
            }
        }

        for (var i = 0; i < count; i++)
        {
            solution[i] = matrix[(i * stride) + count] / matrix[(i * stride) + i];
        }

        return true;
    }
}
