using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The noise that a frame asks the decoder to synthesize (ISO/IEC 18181-1, sections C.4.7 and K.5): pseudo-random
/// values, the same for every decoder, high-pass filtered and added to the XYB samples with a strength that depends on
/// their intensity.
/// </summary>
/// <remarks>
/// The random values of each square of the size of a group come from a xorshift128+ generator of eight lanes, seeded with
/// the index of the frame among the frames that are shown, the number of frames that are not shown since, and the
/// position of the square: the synthesis does not depend on the order in which the squares are produced. The values of one
/// row of squares exist at a time, with the last rows of the squares above, which the filter reads.
/// </remarks>
internal static class JpegXlNoise
{
    /// <summary>The number of points of the strength curve.</summary>
    public const int PointCount = 8;

    private const int LaneCount = 8;
    private const int FloatsPerBatch = LaneCount * 2;

    // The filter reads two rows on each side: the last two rows of a row of squares wait for the next squares, and read the
    // two rows above them
    private const int FilterRadius = 2;
    private const int KeptRowCount = 2 * FilterRadius;

    /// <summary>The number of rows that a worker filters at once.</summary>
    private const int RowsPerWorkItem = 16;

    /// <summary>Reads the strength curve: eight values of 10 bits, in units of 1/1024.</summary>
    public static float[] ReadParameters(JpegXlBitReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var result = new float[PointCount];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = reader.ReadBits(10) / 1024f;
        }

        return result;
    }

    /// <summary>Adds the noise to the XYB samples of a frame, at its final resolution.</summary>
    /// <param name="frame">The samples of the frame: X, Y and B.</param>
    /// <param name="strengths">The strength curve.</param>
    /// <param name="groupDimension">The side of the squares that have their own random sequence.</param>
    /// <param name="visibleFrameIndex">The number of frames that are shown up to this one, this one included.</param>
    /// <param name="invisibleFrameIndex">The number of frames that are not shown since the last frame that is shown, this one included.</param>
    /// <param name="baseCorrelationX">The base factor of the prediction of X from Y of the frame.</param>
    /// <param name="baseCorrelationB">The base factor of the prediction of B from Y of the frame.</param>
    /// <param name="maxDegreeOfParallelism">The largest number of threads: the samples do not depend on it.</param>
    /// <param name="scope">The scope of the working memory.</param>
    /// <param name="cancellationToken">The token checked between squares and rows.</param>
    public static void Apply(JpegXlImageBuffer frame, float[] strengths, int groupDimension, uint visibleFrameIndex, uint invisibleFrameIndex, float baseCorrelationX, float baseCorrelationB, int maxDegreeOfParallelism, AllocationScope scope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(strengths);
        ArgumentNullException.ThrowIfNull(scope);
        var hasNoise = false;
        foreach (var strength in strengths)
        {
            hasNoise |= MathF.Abs(strength) > 1e-3f;
        }

        if (!hasNoise)
            return;

        var width = frame.Width;
        var height = frame.Height;
        var stride = checked((KeptRowCount + Math.Min(groupDimension, height)) * width);
        using var noise = Av1PooledArray<float>.Rent(scope, 3L * stride, clear: false);
        var squareCount = ((width - 1) / groupDimension) + 1;
        var workers = JpegXlGroupWorkers.GetWorkerCount(maxDegreeOfParallelism, squareCount, (long)width * height);
        for (var y0 = 0; y0 < height; y0 += groupDimension)
        {
            // The last rows of the squares above, then the squares. The rows of the window start at the row firstRow of the frame
            var firstRow = y0 - KeptRowCount;
            var end = Math.Min(height, y0 + groupDimension);
            if (y0 != 0)
            {
                for (var c = 0; c < 3; c++)
                {
                    var plane = noise.Span.Slice(c * stride, stride);
                    plane[^(KeptRowCount * width)..].CopyTo(plane);
                }
            }

            var top = y0;
            JpegXlGroupWorkers.Run(workers, squareCount, square =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                FillSquare(noise.Span, stride, width, KeptRowCount * width, square * groupDimension, top, Math.Min(groupDimension, width - (square * groupDimension)), end - top, visibleFrameIndex, invisibleFrameIndex);
            });

            // The rows whose neighbors are all known
            var filterStart = Math.Max(0, y0 - FilterRadius);
            var filterEnd = end == height ? height : end - FilterRadius;
            var itemCount = (filterEnd - filterStart + RowsPerWorkItem - 1) / RowsPerWorkItem;
            JpegXlGroupWorkers.Run(workers, itemCount, () => new FilteredRows(scope, width), (rows, item) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var start = filterStart + (item * RowsPerWorkItem);
                for (var y = start; y < Math.Min(filterEnd, start + RowsPerWorkItem); y++)
                {
                    for (var c = 0; c < 3; c++)
                    {
                        HighPassRow(noise.Span.Slice(c * stride, stride), firstRow, rows.GetRow(c), width, height, y);
                    }

                    AddNoise(frame, y, rows, strengths, baseCorrelationX, baseCorrelationB);
                }
            });
        }
    }

    /// <summary>Fills a square of the three planes with its random values.</summary>
    private static void FillSquare(Span<float> noise, int stride, int width, int offset, int x0, int y0, int squareWidth, int squareHeight, uint visibleFrameIndex, uint invisibleFrameIndex)
    {
        Span<ulong> state0 = stackalloc ulong[LaneCount];
        Span<ulong> state1 = stackalloc ulong[LaneCount];
        Span<float> batch = stackalloc float[FloatsPerBatch];
        Seed(state0, state1, visibleFrameIndex, invisibleFrameIndex, (uint)x0, (uint)y0);
        for (var c = 0; c < 3; c++)
        {
            for (var y = 0; y < squareHeight; y++)
            {
                // Every row starts a new batch of 16 values
                var row = noise.Slice((c * stride) + offset + (y * width) + x0, squareWidth);
                for (var x = 0; x < squareWidth; x += FloatsPerBatch)
                {
                    FillBatch(state0, state1, batch);
                    batch[..Math.Min(FloatsPerBatch, squareWidth - x)].CopyTo(row[x..]);
                }
            }
        }
    }

    /// <summary>Adds the filtered noise of a row to the samples of the frame.</summary>
    private static void AddNoise(JpegXlImageBuffer frame, int y, FilteredRows noise, ReadOnlySpan<float> strengths, float baseCorrelationX, float baseCorrelationB)
    {
        var rowX = frame.GetRow(0, y);
        var rowY = frame.GetRow(1, y);
        var rowB = frame.GetRow(2, y);
        var noiseR = noise.GetRow(0);
        var noiseG = noise.GetRow(1);
        var noiseC = noise.GetRow(2);
        for (var x = 0; x < noiseR.Length; x++)
        {
            // The strength follows the intensity of the red and of the green channel; most of the noise is common to both
            var strengthG = GetStrength(strengths, (rowY[x] - rowX[x]) * 0.5f);
            var strengthR = GetStrength(strengths, (rowY[x] + rowX[x]) * 0.5f);
            var common = noiseC[x] * 0.22f * 0.9921875f;
            var red = strengthR * ((0.0078125f * (noiseR[x] * 0.22f)) + common);
            var green = strengthG * ((0.0078125f * (noiseG[x] * 0.22f)) + common);
            var sum = red + green;
            rowX[x] += (baseCorrelationX * sum) + (red - green);
            rowY[x] += sum;
            rowB[x] += baseCorrelationB * sum;
        }
    }

    /// <summary>
    /// The high-pass filter of the noise for one row: 0.16 times the 24 neighbors minus 3.84 times the value, so that a
    /// constant gives zero, the neighbors outside the frame being the mirror image of those inside. Away from the left and
    /// right edges, four samples are filtered at a time, one per lane, with the additions of
    /// <see cref="HighPassRowScalar"/> in the same order.
    /// </summary>
    /// <param name="plane">Rows of the noise of the frame that follow each other: the two rows on each side of the row among them.</param>
    /// <param name="firstRow">The row of the frame of the first row of <paramref name="plane"/>.</param>
    /// <param name="output">Receives the filtered row.</param>
    /// <param name="width">The number of samples of a row.</param>
    /// <param name="height">The number of rows of the frame.</param>
    /// <param name="y">The row of the frame to filter.</param>
    internal static void HighPassRow(ReadOnlySpan<float> plane, int firstRow, Span<float> output, int width, int height, int y)
    {
        if (!Vector128.IsHardwareAccelerated)
        {
            HighPassRowScalar(plane, firstRow, output, width, height, y);
            return;
        }

        Span<int> rows = stackalloc int[(2 * FilterRadius) + 1];
        for (var dy = -FilterRadius; dy <= FilterRadius; dy++)
        {
            rows[dy + FilterRadius] = (Mirror(y + dy, height) - firstRow) * width;
        }

        // The samples from 2 on whose four lanes have their two neighbors on the right inside the row
        var x = Math.Min(2, width);
        HighPassColumns(plane, firstRow, output, width, height, y, 0, x);
        var center = plane.Slice(rows[FilterRadius], width);
        for (; x + Vector128<float>.Count + 2 <= width; x += Vector128<float>.Count)
        {
            var others = AddRow(Vector128<float>.Zero, plane.Slice(rows[0] + x - 2, 8), includeCenter: true);
            others = AddRow(others, plane.Slice(rows[1] + x - 2, 8), includeCenter: true);
            others = AddRow(others, plane.Slice(rows[2] + x - 2, 8), includeCenter: false);
            others = AddRow(others, plane.Slice(rows[3] + x - 2, 8), includeCenter: true);
            others = AddRow(others, plane.Slice(rows[4] + x - 2, 8), includeCenter: true);

            var result = (others * Vector128.Create(0.16f)) + (Vector128.Create(center.Slice(x, Vector128<float>.Count)) * Vector128.Create(-3.84f));
            result.CopyTo(output.Slice(x, Vector128<float>.Count));
        }

        HighPassColumns(plane, firstRow, output, width, height, y, x, width);
    }

    /// <summary>Adds the five values of a row around four samples (four without the center one), left to right.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> AddRow(Vector128<float> sum, ReadOnlySpan<float> row, bool includeCenter)
    {
        sum += Vector128.Create(row[..4]);
        sum += Vector128.Create(row.Slice(1, 4));
        if (includeCenter)
        {
            sum += Vector128.Create(row.Slice(2, 4));
        }

        sum += Vector128.Create(row.Slice(3, 4));
        return sum + Vector128.Create(row.Slice(4, 4));
    }

    /// <summary>The scalar reference of <see cref="HighPassRow"/>.</summary>
    internal static void HighPassRowScalar(ReadOnlySpan<float> plane, int firstRow, Span<float> output, int width, int height, int y)
        => HighPassColumns(plane, firstRow, output, width, height, y, 0, width);

    /// <summary>Filters the samples <paramref name="start"/> to <paramref name="end"/> (excluded) of the row <paramref name="y"/>, one at a time.</summary>
    private static void HighPassColumns(ReadOnlySpan<float> plane, int firstRow, Span<float> output, int width, int height, int y, int start, int end)
    {
        for (var x = start; x < end; x++)
        {
            var others = 0f;
            for (var dy = -FilterRadius; dy <= FilterRadius; dy++)
            {
                var row = plane.Slice((Mirror(y + dy, height) - firstRow) * width, width);
                for (var dx = -FilterRadius; dx <= FilterRadius; dx++)
                {
                    if (dx != 0 || dy != 0)
                    {
                        others += row[Mirror(x + dx, width)];
                    }
                }
            }

            output[x] = (others * 0.16f) + (plane[((y - firstRow) * width) + x] * -3.84f);
        }
    }

    private static float GetStrength(ReadOnlySpan<float> strengths, float intensity)
    {
        const int Scale = PointCount - 2;
        var scaled = MathF.Max(0, intensity * Scale);
        var floor = MathF.Floor(scaled);
        var fraction = scaled - floor;
        if (scaled >= Scale + 1)
        {
            floor = Scale;
            fraction = 1;
        }

        var index = (int)floor;
        var low = strengths[index];
        var value = ((strengths[index + 1] - low) * fraction) + low;
        return MathF.Min(1, MathF.Max(0, value));
    }

    private static void Seed(Span<ulong> state0, Span<ulong> state1, uint seed1, uint seed2, uint seed3, uint seed4)
    {
        state0[0] = SplitMix64((((ulong)seed1 << 32) + seed2) + 0x9E3779B97F4A7C15UL);
        state1[0] = SplitMix64((((ulong)seed3 << 32) + seed4) + 0x9E3779B97F4A7C15UL);
        for (var i = 1; i < LaneCount; i++)
        {
            state0[i] = SplitMix64(state0[i - 1]);
            state1[i] = SplitMix64(state1[i - 1]);
        }
    }

    private static ulong SplitMix64(ulong value)
    {
        value = (value ^ (value >> 30)) * 0xBF58476D1CE4E5B9UL;
        value = (value ^ (value >> 27)) * 0x94D049BB133111EBUL;
        return value ^ (value >> 31);
    }

    /// <summary>Advances the eight lanes and turns their 64-bit outputs into 16 values of the range 1 to 2: the low half of an output, then its high half.</summary>
    private static void FillBatch(Span<ulong> state0, Span<ulong> state1, Span<float> batch)
    {
        for (var i = 0; i < LaneCount; i++)
        {
            var s1 = state0[i];
            var s0 = state1[i];
            var bits = unchecked(s1 + s0);
            state0[i] = s0;
            s1 ^= s1 << 23;
            s1 ^= s0 ^ (s1 >> 18) ^ (s0 >> 5);
            state1[i] = s1;
            batch[2 * i] = BitConverter.UInt32BitsToSingle(((uint)bits >> 9) | 0x3F800000);
            batch[(2 * i) + 1] = BitConverter.UInt32BitsToSingle(((uint)(bits >> 32) >> 9) | 0x3F800000);
        }
    }

    private static int Mirror(int position, int size)
    {
        while (position < 0 || position >= size)
        {
            position = position < 0 ? -position - 1 : (2 * size) - 1 - position;
        }

        return position;
    }

    /// <summary>The filtered noise of the three planes for one row: the working memory of a worker.</summary>
    private sealed class FilteredRows(AllocationScope scope, int width) : IDisposable
    {
        private readonly Av1PooledArray<float> _samples = Av1PooledArray<float>.Rent(scope, 3L * width, clear: false);

        public Span<float> GetRow(int plane) => _samples.Span.Slice(plane * width, width);

        public void Dispose() => _samples.Dispose();
    }
}
