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
/// <para>
/// The frame is read once, from its first row to its last one: only the rows that the next response needs are kept. The
/// threshold of Harris and Shi-Tomasi, a fraction of the largest response, is known at the end: until then, the candidates
/// are kept above the fraction of the largest response so far, which is not greater.
/// </para>
/// </remarks>
internal static class CornerDetector
{
    /// <summary>The number of candidates charged to the scope at once.</summary>
    private const int CandidatesPerCharge = 4096;

    private static readonly int[] CircleX = [0, 1, 2, 3, 3, 3, 2, 1, 0, -1, -2, -3, -3, -3, -2, -1];
    private static readonly int[] CircleY = [-3, -3, -2, -1, 0, 1, 2, 3, 3, 3, 2, 1, 0, -1, -2, -3];

    /// <exception cref="ImageResourceLimitException">The working memory exceeds the allocation limit.</exception>
    /// <exception cref="OperationCanceledException">The operation was canceled.</exception>
    public static IReadOnlyList<ImageCorner> Detect(AllocationScope scope, PixelFormat format, scoped in PixelLease lease, CornerDetectionOptions options, CancellationToken cancellationToken)
    {
        using var candidates = new CandidateList(scope);
        double threshold;
        if (options.Method == CornerDetectionMethod.Fast)
        {
            threshold = double.Epsilon;
            FindFastCandidates(scope, format, lease, options.FastThreshold, threshold, candidates, cancellationToken);
        }
        else
        {
            var largest = FindStructureTensorCandidates(scope, format, lease, options, candidates, allResponses: default, cancellationToken);
            if (!(largest > 0))
                return [];

            threshold = largest * options.ResponseThreshold;
        }

        return Select(candidates.Corners, threshold, options, cancellationToken);
    }

    /// <summary>Computes the Harris or Shi-Tomasi response of every pixel, one row after the other (a test compares them with another implementation).</summary>
    internal static void ComputeStructureTensorResponses(AllocationScope scope, PixelFormat format, scoped in PixelLease lease, Span<double> responses, CornerDetectionOptions options, CancellationToken cancellationToken)
    {
        using var candidates = new CandidateList(scope);
        FindStructureTensorCandidates(scope, format, lease, options, candidates, responses, cancellationToken);
    }

    /// <summary>Reads the luma premultiplied by alpha of every pixel of a row, as a fraction of the largest sample.</summary>
    private static void ReadLuma(PixelFormat format, scoped in PixelLease lease, int y, PooledBuffer row, Span<double> luma)
    {
        var width = luma.Length;
        var max = (double)(ToneSamples.GetLevelCount(format) - 1);
        var samples = ToneSamples.GetSamples(row, width);
        var levels = ToneSamples.GetLuma(row, width);
        ToneSamples.Read(format, lease.GetRowBytes(y)[..(width * PixelFormats.GetBytesPerPixel(format))], samples);
        ToneSamples.ComputeLuma(samples, levels);
        for (var x = 0; x < luma.Length; x++)
        {
            luma[x] = levels[x] * (samples[(4 * x) + 3] / max) / max;
        }
    }

    /// <summary>
    /// Finds the candidates of the Harris or Shi-Tomasi responses, a superset of those above the threshold, and returns the
    /// largest response. The responses are copied to <paramref name="allResponses"/> unless it is empty.
    /// </summary>
    private static double FindStructureTensorCandidates(AllocationScope scope, PixelFormat format, scoped in PixelLease lease, CornerDetectionOptions options, CandidateList candidates, Span<double> allResponses, CancellationToken cancellationToken)
    {
        var width = lease.Width;
        var height = lease.Height;
        var weights = GaussianKernel.Create(options.Sigma);
        var radius = weights.Length / 2;
        var tensorRows = Math.Min(weights.Length, height);

        // The rows of the luma around the row of the derivatives, the products of the derivatives, their rows smoothed
        // horizontally around the row of the response, the smoothed products, and the responses around the tested row
        using var buffer = ResampleWeights.Rent<double>(scope, (3L + 3 + (3L * tensorRows) + 3 + 3) * width);
        using var sampleRow = ToneSamples.RentRow(scope, width);
        var rows = unsafe(MemoryMarshal.Cast<byte, double>(buffer.Span));
        var luma = new RowRing(rows, 3, width);
        var products = new RowRing(rows[(3 * width)..], 3, width);
        var tensorXx = new RowRing(rows[(6 * width)..], tensorRows, width);
        var tensorYy = new RowRing(rows[((6 + tensorRows) * width)..], tensorRows, width);
        var tensorXy = new RowRing(rows[((6 + (2 * tensorRows)) * width)..], tensorRows, width);
        var smoothed = new RowRing(rows[((6 + (3 * tensorRows)) * width)..], 3, width);
        var responses = new RowRing(rows[((9 + (3 * tensorRows)) * width)..], 3, width);
        var largest = 0.0;
        var lumaCount = 0;
        var tensorCount = 0;
        for (var y = 0; y < height; y++)
        {
            if (y % ProcessingKernels.RowsPerCancellationCheck == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            for (; tensorCount <= Math.Min(y + radius, height - 1); tensorCount++)
            {
                for (; lumaCount <= Math.Min(tensorCount + 1, height - 1); lumaCount++)
                {
                    ReadLuma(format, lease, lumaCount, sampleRow, luma[lumaCount]);
                }

                ComputeProducts(luma[Math.Max(tensorCount - 1, 0)], luma[tensorCount], luma[Math.Min(tensorCount + 1, height - 1)], products[0], products[1], products[2]);
                SmoothRow(products[0], tensorXx[tensorCount], weights);
                SmoothRow(products[1], tensorYy[tensorCount], weights);
                SmoothRow(products[2], tensorXy[tensorCount], weights);
            }

            SmoothColumns(tensorXx, y, height, smoothed[0], weights);
            SmoothColumns(tensorYy, y, height, smoothed[1], weights);
            SmoothColumns(tensorXy, y, height, smoothed[2], weights);
            largest = Math.Max(largest, ComputeResponses(smoothed[0], smoothed[1], smoothed[2], responses[y], options));
            if (!allResponses.IsEmpty)
            {
                responses[y].CopyTo(allResponses[(y * width)..]);
            }

            if (y > 0)
            {
                candidates.AddLocalMaxima(responses, y - 1, height, largest * options.ResponseThreshold);
            }
        }

        candidates.AddLocalMaxima(responses, height - 1, height, largest * options.ResponseThreshold);
        return largest;
    }

    /// <summary>Computes the products of the Sobel derivatives of a row, from the luma of the row and of the ones above and below.</summary>
    private static void ComputeProducts(ReadOnlySpan<double> above, ReadOnlySpan<double> row, ReadOnlySpan<double> below, Span<double> xx, Span<double> yy, Span<double> xy)
    {
        for (var x = 0; x < row.Length; x++)
        {
            var left = Math.Max(x - 1, 0);
            var right = Math.Min(x + 1, row.Length - 1);
            var gx = ((above[right] - above[left]) + (2 * (row[right] - row[left])) + (below[right] - below[left])) / 8;
            var gy = ((below[left] - above[left]) + (2 * (below[x] - above[x])) + (below[right] - above[right])) / 8;
            xx[x] = gx * gx;
            yy[x] = gy * gy;
            xy[x] = gx * gy;
        }
    }

    /// <summary>Computes the Harris or Shi-Tomasi response of every pixel of a row and returns the largest one, or 0.</summary>
    private static double ComputeResponses(ReadOnlySpan<double> xx, ReadOnlySpan<double> yy, ReadOnlySpan<double> xy, Span<double> responses, CornerDetectionOptions options)
    {
        var largest = 0.0;
        for (var x = 0; x < responses.Length; x++)
        {
            var a = xx[x];
            var c = yy[x];
            var b = xy[x];
            var trace = a + c;
            var response = options.Method == CornerDetectionMethod.ShiTomasi
                ? (trace - Math.Sqrt(((a - c) * (a - c)) + (4 * b * b))) / 2
                : ((a * c) - (b * b)) - (options.HarrisK * trace * trace);
            responses[x] = response;
            largest = Math.Max(largest, response);
        }

        return largest;
    }

    /// <summary>
    /// Smooths a row with the weights, the pixels beyond the edges being the edge pixels. The row is accumulated from 0 by
    /// the taps, in their order: the sum of each pixel is the one of the scalar loop, computed for all the pixels at once.
    /// </summary>
    internal static void SmoothRow(ReadOnlySpan<double> source, Span<double> target, double[] weights)
    {
        var width = source.Length;
        var radius = weights.Length / 2;

        // The pixels whose taps are all inside the row; the others clamp the taps to the edges
        var interiorStart = Math.Min(radius, width);
        var interiorEnd = Math.Max(width - radius, interiorStart);
        for (var x = 0; x < interiorStart; x++)
        {
            target[x] = SmoothClamped(source, x, weights, radius);
        }

        for (var x = interiorEnd; x < width; x++)
        {
            target[x] = SmoothClamped(source, x, weights, radius);
        }

        if (interiorEnd == interiorStart)
            return;

        var interior = target[interiorStart..interiorEnd];
        interior.Clear();
        for (var k = 0; k < weights.Length; k++)
        {
            AddWeighted(interior, source.Slice(interiorStart + k - radius, interior.Length), weights[k]);
        }
    }

    /// <summary>
    /// Smooths the columns at a row of a plane of <paramref name="height"/> rows, the rows beyond the edges being the edge
    /// rows, with the sums of <see cref="SmoothRow"/>: the rows within the radius are read.
    /// </summary>
    internal static void SmoothColumns(scoped in RowRing rows, int y, int height, Span<double> target, double[] weights)
    {
        var radius = weights.Length / 2;
        target.Clear();
        for (var k = 0; k < weights.Length; k++)
        {
            AddWeighted(target, rows[Math.Clamp(y + k - radius, 0, height - 1)], weights[k]);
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

    /// <summary>Finds the candidates of the FAST-9 scores.</summary>
    private static void FindFastCandidates(AllocationScope scope, PixelFormat format, scoped in PixelLease lease, double fastThreshold, double threshold, CandidateList candidates, CancellationToken cancellationToken)
    {
        // The rows of the luma around the row of the scores, and the scores around the tested row
        var width = lease.Width;
        var height = lease.Height;
        using var buffer = ResampleWeights.Rent<double>(scope, (7L + 3) * width);
        using var sampleRow = ToneSamples.RentRow(scope, width);
        var rows = unsafe(MemoryMarshal.Cast<byte, double>(buffer.Span));
        var luma = new RowRing(rows, 7, width);
        var responses = new RowRing(rows[(7 * width)..], 3, width);
        var lumaCount = 0;
        for (var y = 0; y < height; y++)
        {
            if (y % ProcessingKernels.RowsPerCancellationCheck == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            responses[y].Clear();
            if (y >= 3 && y < height - 3)
            {
                for (; lumaCount <= y + 3; lumaCount++)
                {
                    ReadLuma(format, lease, lumaCount, sampleRow, luma[lumaCount]);
                }

                ComputeFast(luma, y, responses[y], fastThreshold);
            }

            if (y > 0)
            {
                candidates.AddLocalMaxima(responses, y - 1, height, threshold);
            }
        }

        candidates.AddLocalMaxima(responses, height - 1, height, threshold);
    }

    /// <summary>Computes the FAST-9 score of the pixels of a row, at least 3 rows from the edges: a pixel that is not a corner keeps its response, 0.</summary>
    private static void ComputeFast(scoped in RowRing luma, int y, Span<double> responses, double threshold)
    {
        Span<int> states = stackalloc int[16];
        var row = luma[y];
        var northRow = luma[y - 3];
        var southRow = luma[y + 3];
        for (var x = 3; x < row.Length - 3; x++)
        {
            var center = row[x];

            // 9 contiguous pixels of the circle hold 2 of the 4 at its compass points (0, 4, 8 and 12): without 2 brighter
            // or 2 darker ones there, the pixel is not a corner
            var north = northRow[x];
            var east = row[x + 3];
            var south = southRow[x];
            var west = row[x - 3];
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
                var value = luma[y + CircleY[i]][x + CircleX[i]];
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
                responses[x] = Math.Max(brighter, darker);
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

    /// <summary>Keeps the candidates above the threshold, the strongest first, at least the minimum distance apart.</summary>
    private static List<ImageCorner> Select(List<ImageCorner> candidates, double threshold, CornerDetectionOptions options, CancellationToken cancellationToken)
    {
        candidates.RemoveAll(corner => corner.Response < threshold);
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

    /// <summary>Gets whether a response is greater than those of the neighbors before it in row order and not less than those after it; the row above or below is empty beyond the edges.</summary>
    private static bool IsLocalMaximum(ReadOnlySpan<double> above, ReadOnlySpan<double> row, ReadOnlySpan<double> below, int x)
    {
        var response = row[x];
        for (var nx = Math.Max(x - 1, 0); nx <= Math.Min(x + 1, row.Length - 1); nx++)
        {
            if (!above.IsEmpty && above[nx] >= response)
                return false;

            if (nx < x ? row[nx] >= response : row[nx] > response)
                return false;

            if (!below.IsEmpty && below[nx] > response)
                return false;
        }

        return true;
    }

    /// <summary>The last rows of a plane that is computed row by row.</summary>
    internal readonly ref struct RowRing(Span<double> rows, int rowCount, int width)
    {
        private readonly Span<double> _rows = rows[..(rowCount * width)];

        /// <summary>Gets a row of the plane: the one written last at its place in the ring.</summary>
        public Span<double> this[int y] => _rows.Slice(y % rowCount * width, width);
    }

    /// <summary>
    /// The local maxima of the responses, up to a quarter of the pixels, charged to the scope as they are found, twice their
    /// size for the copy the list makes when it grows.
    /// </summary>
    private sealed class CandidateList(AllocationScope scope) : IDisposable
    {
        private readonly List<AllocationCharge> _charges = [];

        public List<ImageCorner> Corners { get; } = [];

        /// <summary>Adds the local maxima of a row that are at least the threshold.</summary>
        public void AddLocalMaxima(scoped in RowRing responses, int y, int height, double threshold)
        {
            var above = y > 0 ? responses[y - 1] : default;
            var row = responses[y];
            var below = y + 1 < height ? responses[y + 1] : default;
            for (var x = 0; x < row.Length; x++)
            {
                if (row[x] >= threshold && IsLocalMaximum(above, row, below, x))
                {
                    if (Corners.Count % CandidatesPerCharge == 0)
                    {
                        _charges.Add(scope.Charge(2L * CandidatesPerCharge * Unsafe.SizeOf<ImageCorner>(), AllocationKind.Temporary));
                    }

                    Corners.Add(new ImageCorner(x, y, row[x]));
                }
            }
        }

        public void Dispose()
        {
            foreach (var charge in _charges)
            {
                charge.Dispose();
            }

            _charges.Clear();
        }
    }
}
