using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The corner detectors of <see cref="ImageProcessingExtensions.DetectCorners(ImageFrame, CornerDetectionOptions?, CancellationToken)"/>:
/// Harris and Stephens ("A Combined Corner and Edge Detector", 1988), Shi and Tomasi ("Good Features to Track", 1994) and
/// the FAST-9 segment test of Rosten and Drummond ("Machine Learning for High-Speed Corner Detection", 2006).
/// </summary>
/// <remarks>
/// <para>
/// The frame is read as its Rec. 709 luma premultiplied by alpha, as a fraction of the largest sample (floating-point
/// samples binned to 65,536 levels, <see cref="ToneSamples"/>). The structure tensor of Harris and Shi-Tomasi is made of the
/// products of the Sobel derivatives (divided by 8, the pixels beyond the edges being the edge pixels), each smoothed by
/// the Gaussian weights of <see cref="GaussianKernel"/>, rows then columns, with the same edges.
/// </para>
/// <para>
/// The FAST circle is the 16 pixels at distance 3 of the Bresenham circle; the pixels nearer than 3 to an edge are not
/// tested. The score of a corner is the larger of the sums of <c>|I(q) - I(p)| - t</c> over the brighter and over the
/// darker pixels of the circle.
/// </para>
/// <para>
/// A candidate is a local maximum of the response among its 8 neighbors (greater than those before it in row order, not
/// less than those after it) above the threshold; the candidates are sorted by response, then by row, then by column, and
/// kept unless a kept corner is within the minimum distance. Everything is computed with additions, multiplications,
/// divisions and square roots in double precision, so the result does not depend on the platform.
/// </para>
/// </remarks>
internal static class CornerDetector
{
    /// <summary>The number of candidates charged to the scope at once.</summary>
    private const int CandidatesPerCharge = 4096;

    private static readonly int[] CircleX = [0, 1, 2, 3, 3, 3, 2, 1, 0, -1, -2, -3, -3, -3, -2, -1];
    private static readonly int[] CircleY = [-3, -3, -2, -1, 0, 1, 2, 3, 3, 3, 2, 1, 0, -1, -2, -3];

    public static IReadOnlyList<ImageCorner> Detect(AllocationScope scope, PixelFormat format, scoped in PixelLease lease, CornerDetectionOptions options, CancellationToken cancellationToken)
    {
        var width = lease.Width;
        var height = lease.Height;
        var count = (long)width * height;
        using var lumaBuffer = ResampleWeights.Rent<double>(scope, count);
        using var responseBuffer = ResampleWeights.Rent<double>(scope, count);
        var luma = unsafe(MemoryMarshal.Cast<byte, double>(lumaBuffer.Span))[..(int)count];
        var responses = unsafe(MemoryMarshal.Cast<byte, double>(responseBuffer.Span))[..(int)count];
        ReadLuma(scope, format, lease, luma, cancellationToken);

        double threshold;
        if (options.Method == CornerDetectionMethod.Fast)
        {
            ComputeFast(luma, responses, width, height, options.FastThreshold, cancellationToken);
            threshold = double.Epsilon;
        }
        else
        {
            var largest = ComputeStructureTensorResponses(scope, luma, responses, width, height, options, cancellationToken);
            if (!(largest > 0))
                return [];

            threshold = largest * options.ResponseThreshold;
        }

        return Select(scope, responses, width, height, threshold, options, cancellationToken);
    }

    /// <summary>Reads the luma premultiplied by alpha of every pixel, as a fraction of the largest sample.</summary>
    internal static void ReadLuma(AllocationScope scope, PixelFormat format, scoped in PixelLease lease, Span<double> luma, CancellationToken cancellationToken)
    {
        var width = lease.Width;
        var max = (double)(ToneSamples.GetLevelCount(format) - 1);
        var bytesPerPixel = PixelFormats.GetBytesPerPixel(format);
        using var row = ToneSamples.RentRow(scope, width);
        var samples = ToneSamples.GetSamples(row, width);
        var levels = ToneSamples.GetLuma(row, width);
        for (var y = 0; y < lease.Height; y++)
        {
            if (y % ProcessingKernels.RowsPerCancellationCheck == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            ToneSamples.Read(format, lease.GetRowBytes(y)[..(width * bytesPerPixel)], samples);
            ToneSamples.ComputeLuma(samples, levels);
            for (var x = 0; x < width; x++)
            {
                luma[(y * width) + x] = levels[x] * (samples[(4 * x) + 3] / max) / max;
            }
        }
    }

    /// <summary>Computes the Harris or Shi-Tomasi response of every pixel and returns the largest one.</summary>
    internal static double ComputeStructureTensorResponses(AllocationScope scope, ReadOnlySpan<double> luma, Span<double> responses, int width, int height, CornerDetectionOptions options, CancellationToken cancellationToken)
    {
        var count = (long)width * height;
        using var tensorBuffer = ResampleWeights.Rent<double>(scope, 3 * count);
        using var temporaryBuffer = ResampleWeights.Rent<double>(scope, count);
        var tensor = unsafe(MemoryMarshal.Cast<byte, double>(tensorBuffer.Span))[..(int)(3 * count)];
        var temporary = unsafe(MemoryMarshal.Cast<byte, double>(temporaryBuffer.Span))[..(int)count];
        var xx = tensor[..(int)count];
        var yy = tensor.Slice((int)count, (int)count);
        var xy = tensor.Slice((int)(2 * count), (int)count);
        for (var y = 0; y < height; y++)
        {
            if (y % ProcessingKernels.RowsPerCancellationCheck == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var above = Math.Max(y - 1, 0) * width;
            var row = y * width;
            var below = Math.Min(y + 1, height - 1) * width;
            for (var x = 0; x < width; x++)
            {
                var left = Math.Max(x - 1, 0);
                var right = Math.Min(x + 1, width - 1);
                var gx = ((luma[above + right] - luma[above + left]) + (2 * (luma[row + right] - luma[row + left])) + (luma[below + right] - luma[below + left])) / 8;
                var gy = ((luma[below + left] - luma[above + left]) + (2 * (luma[below + x] - luma[above + x])) + (luma[below + right] - luma[above + right])) / 8;
                xx[row + x] = gx * gx;
                yy[row + x] = gy * gy;
                xy[row + x] = gx * gy;
            }
        }

        var weights = GaussianKernel.Create(options.Sigma);
        Smooth(xx, temporary, width, height, weights, cancellationToken);
        Smooth(yy, temporary, width, height, weights, cancellationToken);
        Smooth(xy, temporary, width, height, weights, cancellationToken);

        var largest = 0.0;
        for (var i = 0; i < responses.Length; i++)
        {
            var a = xx[i];
            var c = yy[i];
            var b = xy[i];
            var trace = a + c;
            var response = options.Method == CornerDetectionMethod.ShiTomasi
                ? (trace - Math.Sqrt(((a - c) * (a - c)) + (4 * b * b))) / 2
                : ((a * c) - (b * b)) - (options.HarrisK * trace * trace);
            responses[i] = response;
            largest = Math.Max(largest, response);
        }

        return largest;
    }

    /// <summary>
    /// Smooths a plane with separable weights, rows then columns, the pixels beyond the edges being the edge pixels. Every
    /// output row is accumulated from 0 by the weighted rows of the taps, in their order: the sum of each pixel is the one
    /// of the scalar loop, computed for the pixels of a row at once.
    /// </summary>
    internal static void Smooth(Span<double> plane, Span<double> temporary, int width, int height, double[] weights, CancellationToken cancellationToken)
    {
        var radius = weights.Length / 2;

        // The pixels whose taps are all inside the row; the others clamp the taps to the edges
        var interiorStart = Math.Min(radius, width);
        var interiorEnd = Math.Max(width - radius, interiorStart);
        for (var y = 0; y < height; y++)
        {
            if (y % ProcessingKernels.RowsPerCancellationCheck == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var source = plane.Slice(y * width, width);
            var target = temporary.Slice(y * width, width);
            for (var x = 0; x < interiorStart; x++)
            {
                target[x] = SmoothClamped(source, x, weights, radius);
            }

            for (var x = interiorEnd; x < width; x++)
            {
                target[x] = SmoothClamped(source, x, weights, radius);
            }

            if (interiorEnd == interiorStart)
                continue;

            var interior = target[interiorStart..interiorEnd];
            interior.Clear();
            for (var k = 0; k < weights.Length; k++)
            {
                AddWeighted(interior, source.Slice(interiorStart + k - radius, interior.Length), weights[k]);
            }
        }

        for (var y = 0; y < height; y++)
        {
            if (y % ProcessingKernels.RowsPerCancellationCheck == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var target = plane.Slice(y * width, width);
            target.Clear();
            for (var k = 0; k < weights.Length; k++)
            {
                AddWeighted(target, temporary.Slice(Math.Clamp(y + k - radius, 0, height - 1) * width, width), weights[k]);
            }
        }
    }

    /// <summary>The smoothed value of a pixel of a row whose taps beyond the edges read the edge pixels.</summary>
    private static double SmoothClamped(ReadOnlySpan<double> row, int x, double[] weights, int radius)
    {
        var sum = 0.0;
        for (var k = 0; k < weights.Length; k++)
        {
            sum += weights[k] * row[Math.Clamp(x + k - radius, 0, row.Length - 1)];
        }

        return sum;
    }

    /// <summary>Adds <c>weight * source[i]</c> to every <c>target[i]</c>: a multiplication then an addition, as the scalar sums.</summary>
    private static void AddWeighted(Span<double> target, ReadOnlySpan<double> source, double weight)
    {
        var i = 0;
        if (Vector.IsHardwareAccelerated && target.Length >= Vector<double>.Count)
        {
            var weights = new Vector<double>(weight);
            for (; i <= target.Length - Vector<double>.Count; i += Vector<double>.Count)
            {
                var sum = new Vector<double>(target[i..]) + (weights * new Vector<double>(source[i..]));
                sum.CopyTo(target[i..]);
            }
        }

        for (; i < target.Length; i++)
        {
            target[i] += weight * source[i];
        }
    }

    /// <summary>Computes the FAST-9 score of every pixel: 0 for a pixel that is not a corner.</summary>
    private static void ComputeFast(ReadOnlySpan<double> luma, Span<double> responses, int width, int height, double threshold, CancellationToken cancellationToken)
    {
        responses.Clear();
        Span<int> states = stackalloc int[16];
        for (var y = 3; y < height - 3; y++)
        {
            if (y % ProcessingKernels.RowsPerCancellationCheck == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var row = y * width;
            for (var x = 3; x < width - 3; x++)
            {
                var center = luma[row + x];

                // 9 contiguous pixels of the circle hold 2 of the 4 at its compass points (0, 4, 8 and 12): without 2 brighter
                // or 2 darker ones there, the pixel is not a corner
                var north = luma[row - (3 * width) + x];
                var east = luma[row + x + 3];
                var south = luma[row + (3 * width) + x];
                var west = luma[row + x - 3];
                var high = center + threshold;
                var low = center - threshold;
                var brighterPoints = (north > high ? 1 : 0) + (east > high ? 1 : 0) + (south > high ? 1 : 0) + (west > high ? 1 : 0);
                var darkerPoints = (north < low ? 1 : 0) + (east < low ? 1 : 0) + (south < low ? 1 : 0) + (west < low ? 1 : 0);
                if (brighterPoints < 2 && darkerPoints < 2)
                    continue;

                var brighter = 0.0;
                var darker = 0.0;
                for (var i = 0; i < 16; i++)
                {
                    var value = luma[((y + CircleY[i]) * width) + x + CircleX[i]];
                    if (value > center + threshold)
                    {
                        states[i] = 1;
                        brighter += value - center - threshold;
                    }
                    else if (value < center - threshold)
                    {
                        states[i] = -1;
                        darker += center - value - threshold;
                    }
                    else
                    {
                        states[i] = 0;
                    }
                }

                if (HasArc(states, 1) || HasArc(states, -1))
                {
                    responses[(y * width) + x] = Math.Max(brighter, darker);
                }
            }
        }
    }

    /// <summary>Gets whether 9 contiguous pixels of the circle (wrapping around) have a state.</summary>
    private static bool HasArc(ReadOnlySpan<int> states, int state)
    {
        var run = 0;
        for (var i = 0; i < 16 + 8; i++)
        {
            if (states[i % 16] == state)
            {
                run++;
                if (run >= 9)
                    return true;
            }
            else
            {
                run = 0;
            }
        }

        return false;
    }

    /// <summary>
    /// Keeps the local maxima above the threshold, the strongest first, at least the minimum distance apart. The
    /// candidates, up to a quarter of the pixels, are charged to the scope as they are found, twice their size for the
    /// copy the list makes when it grows.
    /// </summary>
    private static List<ImageCorner> Select(AllocationScope scope, ReadOnlySpan<double> responses, int width, int height, double threshold, CornerDetectionOptions options, CancellationToken cancellationToken)
    {
        var charges = new List<AllocationCharge>();
        try
        {
            var candidates = new List<ImageCorner>();
            for (var y = 0; y < height; y++)
            {
                if (y % ProcessingKernels.RowsPerCancellationCheck == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                for (var x = 0; x < width; x++)
                {
                    var response = responses[(y * width) + x];
                    if (response >= threshold && IsLocalMaximum(responses, width, height, x, y, response))
                    {
                        if (candidates.Count % CandidatesPerCharge == 0)
                        {
                            charges.Add(scope.Charge(2L * CandidatesPerCharge * Unsafe.SizeOf<ImageCorner>(), AllocationKind.Temporary));
                        }

                        candidates.Add(new ImageCorner(x, y, response));
                    }
                }
            }

            return Select(candidates, options, cancellationToken);
        }
        finally
        {
            foreach (var charge in charges)
            {
                charge.Dispose();
            }
        }
    }

    private static List<ImageCorner> Select(List<ImageCorner> candidates, CornerDetectionOptions options, CancellationToken cancellationToken)
    {

        candidates.Sort(static (a, b) =>
        {
            var byResponse = b.Response.CompareTo(a.Response);
            if (byResponse != 0)
                return byResponse;

            var byRow = a.Y.CompareTo(b.Y);
            return byRow != 0 ? byRow : a.X.CompareTo(b.X);
        });

        // The kept corners by cells of the minimum distance: a closer corner is in the cell of the candidate or a neighbor
        var corners = new List<ImageCorner>();
        var cells = new Dictionary<(int X, int Y), List<ImageCorner>>();
        var cellSize = options.MinDistance;
        var minDistanceSquared = (long)cellSize * cellSize;
        for (var i = 0; i < candidates.Count; i++)
        {
            if (i % 4096 == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var candidate = candidates[i];
            var cellX = candidate.X / cellSize;
            var cellY = candidate.Y / cellSize;
            if (HasCloseCorner(cells, cellX, cellY, candidate, minDistanceSquared))
                continue;

            corners.Add(candidate);
            if (!cells.TryGetValue((cellX, cellY), out var cell))
            {
                cell = [];
                cells.Add((cellX, cellY), cell);
            }

            cell.Add(candidate);
            if (corners.Count == options.MaxCorners)
                break;
        }

        return corners;
    }

    private static bool HasCloseCorner(Dictionary<(int X, int Y), List<ImageCorner>> cells, int cellX, int cellY, ImageCorner candidate, long minDistanceSquared)
    {
        for (var dy = -1; dy <= 1; dy++)
        {
            for (var dx = -1; dx <= 1; dx++)
            {
                if (!cells.TryGetValue((cellX + dx, cellY + dy), out var cell))
                    continue;

                foreach (var corner in cell)
                {
                    var x = (long)corner.X - candidate.X;
                    var y = (long)corner.Y - candidate.Y;
                    if ((x * x) + (y * y) < minDistanceSquared)
                        return true;
                }
            }
        }

        return false;
    }

    private static bool IsLocalMaximum(ReadOnlySpan<double> responses, int width, int height, int x, int y, double response)
    {
        for (var dy = -1; dy <= 1; dy++)
        {
            for (var dx = -1; dx <= 1; dx++)
            {
                if ((dx == 0 && dy == 0) || (uint)(x + dx) >= (uint)width || (uint)(y + dy) >= (uint)height)
                    continue;

                var neighbor = responses[((y + dy) * width) + x + dx];
                var isBefore = dy < 0 || (dy == 0 && dx < 0);
                if (isBefore ? neighbor >= response : neighbor > response)
                    return false;
            }
        }

        return true;
    }
}
