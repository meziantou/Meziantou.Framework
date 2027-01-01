#if MEZIANTOU_FRAMEWORK_IMAGING
using System.Numerics;

#endif
// Compiled into Meziantou.Framework.Compression and Meziantou.Framework.Imaging, internal to each, in the namespace of each library.
#if MEZIANTOU_FRAMEWORK_IMAGING
namespace Meziantou.Framework.Imaging.Internals.Deflate;
#else
namespace Meziantou.Framework.Compression.Internals.Deflate;
#endif

/// <summary>
/// The logarithms of the estimated sizes. The last bit of <see cref="Math.Log2(double)"/> depends on the platform, and can change a
/// choice of the encoder. Meziantou.Framework.Imaging, whose files are the same on every platform, computes them with operations
/// whose rounding is specified; Meziantou.Framework.Compression keeps the function that its archives were always written with.
/// </summary>
internal static class DeflateMath
{
#if MEZIANTOU_FRAMEWORK_IMAGING
    /// <summary>Computes the base 2 logarithm of a number greater than 0.</summary>
    public static double Log2(long value)
    {
        var exponent = BitOperations.Log2((ulong)value);
        var mantissa = value / (double)(1L << exponent);
        if (mantissa > 1.4142135623730951)
        {
            mantissa /= 2;
            exponent++;
        }

        // ln(m) = 2 * atanh(x), with x = (m - 1) / (m + 1), less than 0.172: the next term of the series is less than 1e-17
        var x = (mantissa - 1) / (mantissa + 1);
        var square = x * x;
        double sum = 0;
        for (var i = 21; i >= 1; i -= 2)
        {
            sum = (sum * square) + (1.0 / i);
        }

        return exponent + (sum * x * 2.8853900817779268); // 2 / ln(2)
    }

    /// <summary>Computes the base 2 logarithm of a number greater than 0, with the precision of the block splitter.</summary>
    public static float Log2Single(int value) => (float)Log2(value);
#else
    /// <summary>Computes the base 2 logarithm of a number greater than 0.</summary>
    public static double Log2(long value) => Math.Log2(value);

    /// <summary>Computes the base 2 logarithm of a number, with the precision of the block splitter.</summary>
    public static float Log2Single(int value) => MathF.Log2(value);
#endif
}
