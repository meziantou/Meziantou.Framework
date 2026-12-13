using System.Numerics;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The weights of the squared errors of a frame: an error is less visible in a block of texture than in a smooth one, so it
/// counts less where the block varies more. The bits go to the blocks where they are seen.
/// </summary>
/// <remarks>
/// <para>
/// The structural similarity (SSIM) of a block loses about its mean squared error over <c>2 * variance + C2</c>, where C2 is
/// <c>(0.03 * 255)^2</c>. A weight is the power 5/16 of the inverse of that activity, relative to the geometric mean of the
/// frame, from 1/4 to 4: the exponent 1 of the definition would trade too much squared error for SSIM. Measured on crops of
/// drawn pages, their JPEG versions and a photograph, at 4 qualities: 6% smaller at equal SSIM and 4% smaller at equal
/// SSIMULACRA 2, for 3% larger at equal PSNR.
/// </para>
/// <para>Integers only: the weights change the decisions of the encoder, whose output is the same on every platform.</para>
/// </remarks>
internal static class Av1DistortionWeights
{
    /// <summary>The number of fractional bits of a weight.</summary>
    public const int WeightBits = 8;

    private const int BlockSize = 8;

    // The fractional bits of an activity, and C2 in that precision
    private const int ActivityBits = 4;
    private const int C2 = 936;

    // The fractional bits of a logarithm, and the limits of the ones of the weights: 1/4 to 4
    private const int LogBits = 8;
    private const int MaxLog = 2 << LogBits;

    /// <summary>Computes the weight of each block of 8x8 samples of a luma plane, in raster order.</summary>
    public static void Compute(Av1Plane plane, int bitDepth, Span<ushort> weights)
    {
        var columns = (plane.Width + BlockSize - 1) / BlockSize;
        var rows = (plane.Height + BlockSize - 1) / BlockSize;

        // The logarithms of the activities take the place of the weights until their mean is known
        var logarithms = weights[..(columns * rows)];
        long sum = 0;
        for (var row = 0; row < rows; row++)
        {
            for (var column = 0; column < columns; column++)
            {
                var logarithm = GetLog2(GetActivity(plane, column * BlockSize, row * BlockSize, bitDepth));
                logarithms[(row * columns) + column] = (ushort)logarithm;
                sum += logarithm;
            }
        }

        var mean = (int)(sum / logarithms.Length);
        foreach (ref var value in logarithms)
        {
            value = (ushort)GetPowerOf2(Math.Clamp((mean - value) * 5 / 16, -MaxLog, MaxLog));
        }
    }

    // 2 * variance + C2 for samples of 8 bits
    private static long GetActivity(Av1Plane plane, int x, int y, int bitDepth)
    {
        var width = Math.Min(BlockSize, plane.Width - x);
        var height = Math.Min(BlockSize, plane.Height - y);
        long sum = 0;
        long squares = 0;
        for (var i = 0; i < height; i++)
        {
            foreach (var sample in plane.GetRow(y + i).Slice(x, width))
            {
                sum += sample;
                squares += sample * sample;
            }
        }

        // The variance times the square of the number of samples, at the precision of the samples
        long count = width * height;
        var scaledVariance = (count * squares) - (sum * sum);
        return C2 + (((scaledVariance << (1 + ActivityBits)) / (count * count)) >> (2 * (bitDepth - 8)));
    }

    // The base 2 logarithm, linear between the powers of two
    private static int GetLog2(long value)
    {
        var exponent = BitOperations.Log2((ulong)value);
        var mantissa = exponent >= LogBits ? value >> (exponent - LogBits) : value << (LogBits - exponent);
        return (exponent << LogBits) + (int)mantissa - (1 << LogBits);
    }

    // The inverse of GetLog2, as a weight
    private static int GetPowerOf2(int logarithm)
    {
        var shifted = logarithm + (WeightBits << LogBits);
        return (((1 << LogBits) + (shifted & ((1 << LogBits) - 1))) << (shifted >> LogBits)) >> LogBits;
    }
}
