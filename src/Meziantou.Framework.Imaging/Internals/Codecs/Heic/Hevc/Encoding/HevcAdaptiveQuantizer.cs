namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The quantization parameter of each coding tree block of a lossy still picture, from its content: the smooth blocks,
/// where an error is easy to see, are quantized more finely than the textures that hide it.
/// </summary>
/// <remarks>
/// <para>
/// The activity of a block of 8x8 luma samples is the binary logarithm of the sum of the magnitudes of the coefficients of
/// its Hadamard transform, DC excluded, squared. For the same variance, this sum is large for a texture, whose energy is
/// in many coefficients, and small for a sharp edge, around which an error is visible. The quantization parameter of a
/// coding tree block follows the difference between its mean activity and the one of the picture.
/// </para>
/// <para>
/// The blocks whose samples are all equal are not counted. Screenshots and drawings have many of them: the differences
/// fade with their number, and the quantization parameter is the one of the slice in every block of a picture that has
/// at least as many of them as of the other ones.
/// </para>
/// </remarks>
internal static class HevcAdaptiveQuantizer
{
    /// <summary>The largest decrease of the quantization parameter.</summary>
    public const int MaxDecrease = 6;

    /// <summary>
    /// The largest increase of the quantization parameter: the one of the chroma blocks follows it, and the colors of a
    /// texture visibly fade with more.
    /// </summary>
    public const int MaxIncrease = 1;

    // The quantization steps for an activity that doubles
    private const int Strength = 2;

    // Added to the square of the sum, in the same unit: the activity of a nearly flat block does not depend on its noise.
    // It is the sum of a texture whose variance is 29
    private const long Floor = 29696;

    private const int BlockSize = 8;

    /// <summary>Gets the quantization parameters of the coding tree blocks of a picture.</summary>
    /// <param name="source">The luma samples of the picture.</param>
    /// <param name="ctbLog2Size">The base 2 logarithm of the size of the coding tree blocks.</param>
    /// <param name="bitDepth">The bit depth of the samples.</param>
    /// <param name="sliceQp"><c>SliceQpY</c>.</param>
    /// <param name="activities">A working buffer: one value for each coding tree block.</param>
    /// <param name="qpY">Receives <c>QpY</c> of each coding tree block, in raster order.</param>
    public static void GetQuantizationParameters(Av1Plane source, int ctbLog2Size, int bitDepth, int sliceQp, Span<int> activities, Span<sbyte> qpY)
    {
        var ctbSize = 1 << ctbLog2Size;
        var widthInCtbs = (source.Width + ctbSize - 1) >> ctbLog2Size;
        var blockCount = 0L;
        var activeBlockCount = 0L;
        var activitySum = 0L;
        var activeCtbCount = 0;
        for (var i = 0; i < qpY.Length; i++)
        {
            var x0 = (i % widthInCtbs) << ctbLog2Size;
            var y0 = (i / widthInCtbs) << ctbLog2Size;
            var sum = 0L;
            var count = 0;
            for (var y = y0; y < Math.Min(y0 + ctbSize, source.Height); y += BlockSize)
            {
                for (var x = x0; x < Math.Min(x0 + ctbSize, source.Width); x += BlockSize)
                {
                    blockCount++;
                    var magnitude = GetMagnitude(source, x, y);
                    if (magnitude is 0)
                        continue;

                    // At most 2 ^ 17 for 8-bit samples
                    magnitude >>= bitDepth - 8;
                    sum += HevcCost.GetLog2((uint)((((long)magnitude * magnitude) >> 8) + Floor));
                    count++;
                }
            }

            activities[i] = count is 0 ? -1 : (int)(sum / count);
            if (count > 0)
            {
                activeBlockCount += count;
                activitySum += activities[i];
                activeCtbCount++;
            }
        }

        var weight = Math.Max(0, (2 * activeBlockCount) - blockCount);
        var mean = activeCtbCount is 0 ? 0 : activitySum / activeCtbCount;
        var divisor = blockCount << HevcCost.LogBits;
        for (var i = 0; i < qpY.Length; i++)
        {
            var offset = activities[i] < 0 ? 0 : DivideRounded(Strength * weight * (activities[i] - mean), divisor);
            qpY[i] = (sbyte)Math.Clamp(sliceQp + Math.Clamp(offset, -MaxDecrease, MaxIncrease), 0, 51);
        }
    }

    // The nearest integer, half away from zero
    private static long DivideRounded(long value, long divisor) => (value + (value < 0 ? -(divisor >> 1) : divisor >> 1)) / divisor;

    // The sum of the magnitudes of the coefficients of the Hadamard transform of a block, apart from the DC one: 0 when its
    // samples are all equal. The last column and the last row of the picture repeat beyond it.
    private static int GetMagnitude(Av1Plane source, int x0, int y0)
    {
        Span<int> block = stackalloc int[BlockSize * BlockSize];
        for (var y = 0; y < BlockSize; y++)
        {
            var row = source.GetRow(Math.Min(y0 + y, source.Height - 1));
            for (var x = 0; x < BlockSize; x++)
            {
                block[(y * BlockSize) + x] = row[Math.Min(x0 + x, source.Width - 1)];
            }
        }

        // A butterfly for each bit of the index of a sample: the three of its column, then the three of its row
        for (var distance = 1; distance < block.Length; distance <<= 1)
        {
            for (var start = 0; start < block.Length; start += 2 * distance)
            {
                for (var i = start; i < start + distance; i++)
                {
                    var first = block[i];
                    var second = block[i + distance];
                    block[i] = first + second;
                    block[i + distance] = first - second;
                }
            }
        }

        var sum = 0;
        foreach (var coefficient in block[1..])
        {
            sum += Math.Abs(coefficient);
        }

        return sum;
    }
}
