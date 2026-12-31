using System.Buffers;
using System.Numerics;
using Meziantou.Framework.Imaging.Internals;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Imaging;
using Meziantou.Framework.WebPlatform.Rendering;

namespace Meziantou.Framework.WebPlatform.PdfRendering;

/// <summary>
/// Rasterizes the blurred shapes of a single color (the shadows of the boxes) as an alpha mask: only the alpha of their pixels
/// changes from one to the other. The blur is the one of <see cref="ImagingRenderingBackend"/> (three box blurs from a
/// deviation of 2 pixels, the weights of the Gaussian below it), computed on the coverage of the shape rather than on the four
/// components of the pixels. The blurred coverage of a rectangle is the product of the ones of its two axes.
/// </summary>
internal static class BlurredShapeMask
{
    /// <summary>The deviation from which the blur is three box blurs, in pixels.</summary>
    private const double MinBoxDeviation = 2;

    /// <summary>The largest deviation of a blur, in pixels and in the coordinates of the items.</summary>
    private const double MaxDeviation = 10_000;

    /// <summary>The largest number of values of the blur of a shape that is not a rectangle.</summary>
    private const long MaxValues = 32 * 1024 * 1024;

    /// <summary>The smallest alpha that is visible: a color whose alpha rounds to 0 in 8 bits is transparent.</summary>
    private const float MinVisibleAlpha = 0.5f / 255;

    /// <summary>Rasterizes a blurred shape in an area whose first pixel is at the origin.</summary>
    /// <param name="item">The item to rasterize.</param>
    /// <param name="toPixels">The transform from the coordinates of the item to the pixels.</param>
    /// <param name="width">The width of the area, in pixels.</param>
    /// <param name="height">The height of the area, in pixels.</param>
    /// <param name="backend">The backend that rasterizes the shapes that are not rectangles.</param>
    /// <param name="mask">The alpha of the pixels, row by row: every value is written when the method returns true.</param>
    /// <returns>Whether the item is a blurred shape of a single color, with a transform that this class supports.</returns>
    public static bool TryRasterize(DisplayItem item, DisplayMatrix toPixels, int width, int height, RenderingBackend backend, Span<byte> mask)
    {
        // The other backends have their own blur, and a glyph can have its own colors
        if (backend is not ImagingRenderingBackend || item is not (DrawRectItem or DrawRoundedRectItem or DrawRingItem or DrawPathItem))
            return false;

        if (PdfGeometry.GetPaint(item) is not { Shader: null, BlendMode: BlendMode.Normal, BlurSigma: > 0 and var sigma } paint || !double.IsFinite(sigma))
            return false;

        if (toPixels.Matrix3d is not null || toPixels.B != 0 || toPixels.C != 0 || !double.IsFinite(toPixels.E) || !double.IsFinite(toPixels.F))
            return false;

        sigma = Math.Min(sigma, MaxDeviation);
        var kernelX = CreateKernel(sigma * Math.Abs(toPixels.A));
        var kernelY = CreateKernel(sigma * Math.Abs(toPixels.D));
        if (kernelX is null || kernelY is null)
            return false;

        var color = paint.Color.A;
        var alpha = float.IsNaN(color) || color < MinVisibleAlpha ? 0 : MathF.Round(Math.Min(color, 1) * ushort.MaxValue, MidpointRounding.ToEven) / ushort.MaxValue;
        if (alpha == 0)
        {
            mask.Clear();
            return true;
        }

        if (GetFilledRectangle(item) is { } rect)
        {
            if (!(rect.Width > 0) || !(rect.Height > 0))
            {
                mask.Clear();
                return true;
            }

            var pixels = PdfGeometry.Transform(toPixels, rect);

            // The coverage of a rectangle with antialiased edges is the product of the ones of its axes, and so is its blur
            var columns = BlurSegment(pixels.Left, pixels.Right, width, kernelX);
            var rows = BlurSegment(pixels.Top, pixels.Bottom, height, kernelY);
            Multiply(columns, rows, alpha, mask);
            return true;
        }

        return RasterizeShape(item, paint, toPixels, width, height, kernelX, kernelY, alpha, backend, mask);
    }

    private static PhysicalRect? GetFilledRectangle(DisplayItem item) => item switch
    {
        DrawRectItem { Paint: { Style: PaintStyle.Fill, AntiAlias: true } } draw => draw.Rect,
        DrawRoundedRectItem { Rect.IsRect: true, Paint: { Style: PaintStyle.Fill, AntiAlias: true } } draw => draw.Rect.Rect,
        _ => null,
    };

    /// <summary>Blurs the coverage of the pixels of an axis by a segment.</summary>
    /// <returns>The blurred coverage of the pixels from 0 to <paramref name="length"/>.</returns>
    private static float[] BlurSegment(double start, double end, int length, Kernel kernel)
    {
        var reach = kernel.Reach;
        var values = new double[length + (2 * reach)];
        for (var i = 0; i < values.Length; i++)
        {
            double pixel = i - reach;
            values[i] = Math.Clamp(Math.Min(end, pixel + 1) - Math.Max(start, pixel), 0, 1);
        }

        var buffer = new double[values.Length];
        kernel.Blur(ref values, ref buffer, values.Length, width: 1);
        var result = new float[length];
        for (var i = 0; i < length; i++)
        {
            result[i] = (float)Math.Clamp(values[i + reach], 0, 1);
        }

        return result;
    }

    /// <summary>Writes the alpha of the pixels whose coverage is the product of the ones of their column and of their row.</summary>
    private static void Multiply(float[] columns, float[] rows, float alpha, Span<byte> mask)
    {
        var width = columns.Length;
        for (var y = 0; y < rows.Length; y++)
        {
            var row = mask.Slice(y * width, width);
            if (y > 0 && rows[y] == rows[y - 1])
            {
                // The rows far from the horizontal edges of the shape are the same
                mask.Slice((y - 1) * width, width).CopyTo(row);
                continue;
            }

            WriteAlpha(columns, rows[y] * alpha, row);
        }
    }

    /// <summary>Writes coverages multiplied by an alpha as bytes, rounded to the nearest value with the ties upward.</summary>
    private static void WriteAlpha(ReadOnlySpan<float> coverage, float alpha, Span<byte> destination)
    {
        var scale = alpha * 255;
        var i = 0;
        if (Vector.IsHardwareAccelerated)
        {
            var count = Vector<float>.Count;
            var scales = new Vector<float>(scale);
            var half = new Vector<float>(0.5f);
            for (; i <= coverage.Length - (4 * count); i += 4 * count)
            {
                var a = Vector.ConvertToInt32((new Vector<float>(coverage[i..]) * scales) + half);
                var b = Vector.ConvertToInt32((new Vector<float>(coverage[(i + count)..]) * scales) + half);
                var c = Vector.ConvertToInt32((new Vector<float>(coverage[(i + (2 * count))..]) * scales) + half);
                var d = Vector.ConvertToInt32((new Vector<float>(coverage[(i + (3 * count))..]) * scales) + half);
                Vector.Narrow(Vector.AsVectorUInt16(Vector.Narrow(a, b)), Vector.AsVectorUInt16(Vector.Narrow(c, d))).CopyTo(destination[i..]);
            }
        }

        for (; i < coverage.Length; i++)
        {
            destination[i] = (byte)(int)((coverage[i] * scale) + 0.5f);
        }
    }

    /// <summary>Rasterizes a shape that is not a rectangle: the backend draws its coverage without the blur.</summary>
    private static bool RasterizeShape(DisplayItem item, DisplayPaint paint, DisplayMatrix toPixels, int width, int height, Kernel kernelX, Kernel kernelY, float alpha, RenderingBackend backend, Span<byte> mask)
    {
        paint = paint with { BlurSigma = 0, Color = new DisplayColor(0, 0, 0, 1) };
        DisplayItem shape = item switch
        {
            DrawRectItem draw => draw with { Paint = paint },
            DrawRoundedRectItem draw => draw with { Paint = paint },
            DrawRingItem draw => draw with { Paint = paint },
            DrawPathItem draw => draw with { Paint = paint },
            _ => throw new ArgumentException("The item is not a shape.", nameof(item)),
        };
        if (PdfGeometry.GetBounds(shape) is not { } bounds)
            return false;

        // The pixels of the shape that the pixels of the area read (with a pixel for the rounding)
        var pixels = PdfGeometry.Transform(toPixels, bounds);
        var left = (int)Math.Clamp(Math.Floor(pixels.Left) - 1, -kernelX.Reach, width + kernelX.Reach);
        var top = (int)Math.Clamp(Math.Floor(pixels.Top) - 1, -kernelY.Reach, height + kernelY.Reach);
        var shapeWidth = (int)Math.Clamp(Math.Ceiling(pixels.Right) + 1, left, width + kernelX.Reach) - left;
        var shapeHeight = (int)Math.Clamp(Math.Ceiling(pixels.Bottom) + 1, top, height + kernelY.Reach) - top;
        if (shapeWidth <= 0 || shapeHeight <= 0)
        {
            mask.Clear();
            return true;
        }

        if ((long)shapeWidth * shapeHeight > MaxValues || (long)width * (height + (2 * kernelY.Reach)) > MaxValues)
            return false;

        using var surface = backend.CreateSurface(shapeWidth, shapeHeight, RenderingSurfaceOptions.Default);
        if (surface is null)
            return false;

        surface.Draw(new DisplayList([SaveItem.Instance, new TransformItem(DisplayMatrix.Translation(-left, -top).PreConcat(toPixels)), shape, RestoreItem.Instance], new PhysicalSize(shapeWidth, shapeHeight)));

        // The rows of the area, with the ones above and below that its pixels read
        var length = width * (height + (2 * kernelY.Reach));
        var coverage = ArrayPool<byte>.Shared.Rent(shapeWidth * shapeHeight * 4);
        var values = ArrayPool<double>.Shared.Rent(length);
        var valuesBuffer = ArrayPool<double>.Shared.Rent(length);
        try
        {
            surface.ReadPixels(0, 0, shapeWidth, shapeHeight, coverage.AsSpan(0, shapeWidth * shapeHeight * 4));
            BlurRows(coverage, shapeWidth, shapeHeight, left, values.AsSpan((top + kernelY.Reach) * width, shapeHeight * width), width, kernelX);
            values.AsSpan(0, (top + kernelY.Reach) * width).Clear();
            values.AsSpan(0, length)[((top + shapeHeight + kernelY.Reach) * width)..].Clear();
            kernelY.Blur(ref values, ref valuesBuffer, length, width);

            var levels = new float[width];
            for (var y = 0; y < height; y++)
            {
                var row = values.AsSpan((y + kernelY.Reach) * width, width);
                for (var x = 0; x < row.Length; x++)
                {
                    levels[x] = (float)Math.Clamp(row[x], 0, 1);
                }

                WriteAlpha(levels, alpha, mask.Slice(y * width, width));
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(coverage);
            ArrayPool<double>.Shared.Return(values);
            ArrayPool<double>.Shared.Return(valuesBuffer);
        }

        return true;
    }

    /// <summary>Blurs the rows of the coverage of a shape (the alpha of RGBA pixels).</summary>
    /// <param name="coverage">The pixels of the shape.</param>
    /// <param name="shapeWidth">The number of pixels of a row of the shape.</param>
    /// <param name="shapeHeight">The number of rows of the shape.</param>
    /// <param name="left">The column of the area of the first pixel of the shape.</param>
    /// <param name="values">The blurred rows, of <paramref name="width"/> values each.</param>
    /// <param name="width">The number of pixels of a row of the area.</param>
    /// <param name="kernel">The blur.</param>
    private static void BlurRows(ReadOnlySpan<byte> coverage, int shapeWidth, int shapeHeight, int left, Span<double> values, int width, Kernel kernel)
    {
        var line = new double[width + (2 * kernel.Reach)];
        var buffer = new double[line.Length];
        for (var y = 0; y < shapeHeight; y++)
        {
            var row = coverage.Slice(y * shapeWidth * 4, shapeWidth * 4);
            var target = values.Slice(y * width, width);
            if (y > 0 && row.SequenceEqual(coverage.Slice((y - 1) * shapeWidth * 4, shapeWidth * 4)))
            {
                // The rows between the corners of a box are the same
                values.Slice((y - 1) * width, width).CopyTo(target);
                continue;
            }

            Array.Clear(line);
            for (var x = 0; x < shapeWidth; x++)
            {
                line[x + left + kernel.Reach] = row[(x * 4) + 3] / 255d;
            }

            kernel.Blur(ref line, ref buffer, line.Length, width: 1);
            line.AsSpan(kernel.Reach, width).CopyTo(target);
        }
    }

    /// <summary>Returns the blur of a deviation in pixels, or null when it is not supported.</summary>
    private static Kernel? CreateKernel(double sigma)
    {
        if (!(sigma > 0) || !double.IsFinite(sigma))
            return null;

        sigma = Math.Min(sigma, MaxDeviation);
        if (sigma >= MinBoxDeviation)
        {
            // https://drafts.fxtf.org/filter-effects/#feGaussianBlurElement: three boxes of d pixels centered on the pixel when d
            // is odd; otherwise one that ends on the pixel, one that starts on it, and one of d + 1 pixels centered on it
            var size = (int)Math.Floor((3 * Math.Sqrt(2 * Math.PI) * sigma / 4) + 0.5);
            var half = size / 2;
            var even = size % 2 == 0 ? 1 : 0;
            return new Kernel([(half, half - even), (half - even, half), (half, half)], weights: null, reach: 3 * half);
        }

        return new Kernel(boxes: [], GaussianKernel.Create(sigma), GaussianKernel.GetRadius(sigma));
    }

    /// <summary>A blur along an axis. What is beyond the values is transparent.</summary>
    /// <param name="boxes">The pixels before and after each pixel that the successive box blurs average.</param>
    /// <param name="weights">The weights of the pixels around each pixel, or null for the box blurs.</param>
    /// <param name="reach">The number of pixels on each side of a pixel that the blur reads.</param>
    private sealed class Kernel((int Before, int After)[] boxes, double[]? weights, int reach)
    {
        public int Reach { get; } = reach;

        /// <summary>Blurs the columns of rows of <paramref name="width"/> values: the result replaces the first <paramref name="length"/> values, and the buffer has the same length.</summary>
        public void Blur(ref double[] values, ref double[] buffer, int length, int width)
        {
            if (weights is not null)
            {
                BlurWithWeights(values.AsSpan(0, length), buffer.AsSpan(0, length), width, weights);
                (values, buffer) = (buffer, values);
                return;
            }

            foreach (var (before, after) in boxes)
            {
                if (width == 1)
                {
                    BoxLine(values.AsSpan(0, length), buffer.AsSpan(0, length), before, after);
                }
                else
                {
                    BoxColumns(values.AsSpan(0, length), buffer.AsSpan(0, length), width, before, after);
                }

                (values, buffer) = (buffer, values);
            }
        }

        private static void BlurWithWeights(ReadOnlySpan<double> source, Span<double> target, int width, double[] weights)
        {
            target.Clear();
            var radius = weights.Length / 2;
            var count = source.Length / width;
            for (var y = 0; y < count; y++)
            {
                var row = target.Slice(y * width, width);
                for (var i = Math.Max(0, y - radius); i <= Math.Min(count - 1, y + radius); i++)
                {
                    var weight = weights[i - y + radius];
                    var line = source.Slice(i * width, width);
                    for (var x = 0; x < row.Length; x++)
                    {
                        row[x] += weight * line[x];
                    }
                }
            }
        }

        private static void BoxLine(ReadOnlySpan<double> source, Span<double> target, int before, int after)
        {
            var size = before + after + 1;
            var sum = 0d;
            for (var i = 0; i < Math.Min(after, source.Length); i++)
            {
                sum += source[i];
            }

            for (var i = 0; i < source.Length; i++)
            {
                if (i + after < source.Length)
                {
                    sum += source[i + after];
                }

                target[i] = sum / size;
                if (i - before >= 0)
                {
                    sum -= source[i - before];
                }
            }
        }

        private static void BoxColumns(ReadOnlySpan<double> source, Span<double> target, int width, int before, int after)
        {
            var count = source.Length / width;
            var factor = 1d / (before + after + 1);
            var sums = new double[width];
            for (var y = 0; y < Math.Min(after, count); y++)
            {
                Step(source.Slice(y * width, width), leaving: default, sums, target: default, factor);
            }

            for (var y = 0; y < count; y++)
            {
                Step(
                    y + after < count ? source.Slice((y + after) * width, width) : default,
                    y - before - 1 >= 0 ? source.Slice((y - before - 1) * width, width) : default,
                    sums,
                    target.Slice(y * width, width),
                    factor);
            }
        }

        /// <summary>Adds the row that enters the box to the sums, removes the one that leaves it, and writes the averages; the rows can be empty.</summary>
        private static void Step(ReadOnlySpan<double> entering, ReadOnlySpan<double> leaving, Span<double> sums, Span<double> target, double factor)
        {
            var x = 0;
            var factors = new Vector<double>(factor);
            for (; x <= sums.Length - Vector<double>.Count; x += Vector<double>.Count)
            {
                var sum = new Vector<double>(sums[x..]);
                if (!entering.IsEmpty)
                {
                    sum += new Vector<double>(entering[x..]);
                }

                if (!leaving.IsEmpty)
                {
                    sum -= new Vector<double>(leaving[x..]);
                }

                sum.CopyTo(sums[x..]);
                if (!target.IsEmpty)
                {
                    (sum * factors).CopyTo(target[x..]);
                }
            }

            for (; x < sums.Length; x++)
            {
                // The same operations as the vectors, in the same order: the result does not depend on their length
                sums[x] += entering.IsEmpty ? 0 : entering[x];
                sums[x] -= leaving.IsEmpty ? 0 : leaving[x];
                if (!target.IsEmpty)
                {
                    target[x] = sums[x] * factor;
                }
            }
        }
    }
}
