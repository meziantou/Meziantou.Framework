using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The transfer functions of the images stored in the XYB color space, other than sRGB (see <see cref="JpegXlColorTransform"/>).
/// </summary>
/// <remarks>
/// The powers and the logarithms in single precision come from the C library, and their last bit is not the same on every platform.
/// These ones are computed in double precision by the vectorized functions of .NET, and the result is rounded: the pixels are the
/// same on every platform, and the vectors make up for the precision.
/// </remarks>
internal static class JpegXlTransferFunctions
{
    /// <summary>Encodes linear samples with the curve of ITU-R BT.709; a negative sample is the opposite of the encoding of its opposite.</summary>
    public static void EncodeBt709(Span<float> samples) => Apply(samples, default(Bt709));

    /// <summary>Encodes linear samples with the curve of SMPTE ST 2084 (PQ); a negative sample is the opposite of the encoding of its opposite.</summary>
    /// <param name="samples">The samples.</param>
    /// <param name="scale">The luminance of a linear sample of 1, for 10,000 nits.</param>
    public static void EncodePq(Span<float> samples, float scale) => Apply(samples, new Pq(scale));

    /// <summary>Encodes linear samples with the curve of ARIB STD-B67 (HLG); a negative sample is the opposite of the encoding of its opposite.</summary>
    public static void EncodeHlg(Span<float> samples) => Apply(samples, default(Hlg));

    /// <summary>Encodes linear samples with a power; the samples up to 1e-5 become 0.</summary>
    public static void EncodeGamma(Span<float> samples, float exponent) => Apply(samples, new Gamma(exponent));

    /// <summary>Multiplies the three components by a power of the luminance of the pixel, to undo the system gamma of an HLG display.</summary>
    public static void ApplyHlgSystemGamma(Span<float> x, Span<float> y, Span<float> b, ReadOnlySpan<float> luminances, float exponent)
    {
        const int BlockLength = 64;
        Span<float> ratios = stackalloc float[BlockLength];
        for (var start = 0; start < x.Length; start += BlockLength)
        {
            var count = Math.Min(BlockLength, x.Length - start);
            var blockX = x.Slice(start, count);
            var blockY = y.Slice(start, count);
            var blockB = b.Slice(start, count);
            var blockRatios = ratios[..count];
            for (var i = 0; i < count; i++)
            {
                // The three rows of a grayscale image are its luminance
                blockRatios[i] = (luminances[0] * blockX[i]) + (luminances[1] * blockY[i]) + (luminances[2] * blockB[i]);
            }

            Apply(blockRatios, new SystemGamma(exponent));
            for (var i = 0; i < count; i++)
            {
                blockX[i] *= blockRatios[i];
                blockY[i] *= blockRatios[i];
                blockB[i] *= blockRatios[i];
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Apply<TCurve>(Span<float> samples, TCurve curve)
        where TCurve : struct, ICurve
    {
        while (samples.Length >= Vector128<float>.Count)
        {
            Encode(Vector128.Create<float>(samples), curve).CopyTo(samples);
            samples = samples[Vector128<float>.Count..];
        }

        if (!samples.IsEmpty)
        {
            Span<float> last = stackalloc float[Vector128<float>.Count];
            last.Clear();
            samples.CopyTo(last);
            Encode(Vector128.Create<float>(last), curve).CopyTo(last);
            last[..samples.Length].CopyTo(samples);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> Encode<TCurve>(Vector128<float> samples, TCurve curve)
        where TCurve : struct, ICurve
    {
        var (lower, upper) = Vector128.Widen(samples);
        var encoded = curve.Encode(Vector256.Create(lower, upper));
        return Vector128.Narrow(encoded.GetLower(), encoded.GetUpper());
    }

    /// <summary>Computes a power of values that are not negative.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<double> Pow(Vector256<double> value, double exponent) => Vector256.Exp(Vector256.Log(value) * exponent);

    private interface ICurve
    {
        Vector256<double> Encode(Vector256<double> samples);
    }

    private readonly struct Bt709 : ICurve
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector256<double> Encode(Vector256<double> samples)
        {
            var magnitude = Vector256.Abs(samples);
            var power = (1.099 * Pow(magnitude, 0.45)) - Vector256.Create(0.099);
            var encoded = Vector256.ConditionalSelect(Vector256.LessThan(magnitude, Vector256.Create(0.018)), 4.5 * magnitude, power);
            return Vector256.CopySign(encoded, samples);
        }
    }

    private readonly struct Pq(double scale) : ICurve
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector256<double> Encode(Vector256<double> samples)
        {
            const double M1 = 2610.0 / 16384;
            const double M2 = 2523.0 / 4096 * 128;
            const double C1 = 3424.0 / 4096;
            const double C2 = 2413.0 / 4096 * 32;
            const double C3 = 2392.0 / 4096 * 32;
            var power = Pow(Vector256.Abs(samples) * scale, M1);
            var encoded = Pow((Vector256.Create(C1) + (C2 * power)) / (Vector256<double>.One + (C3 * power)), M2);
            return Vector256.CopySign(encoded, samples);
        }
    }

    private readonly struct Hlg : ICurve
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector256<double> Encode(Vector256<double> samples)
        {
            const double A = 0.17883277;
            const double B = 0.28466892;
            const double C = 0.55991073;
            var magnitude = Vector256.Abs(samples);
            var logarithm = (A * Vector256.Log((12.0 * magnitude) - Vector256.Create(B))) + Vector256.Create(C);
            var encoded = Vector256.ConditionalSelect(Vector256.LessThanOrEqual(magnitude, Vector256.Create(1.0 / 12)), Vector256.Sqrt(3.0 * magnitude), logarithm);
            return Vector256.CopySign(encoded, samples);
        }
    }

    private readonly struct Gamma(double exponent) : ICurve
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector256<double> Encode(Vector256<double> samples)
            => Vector256.ConditionalSelect(Vector256.LessThanOrEqual(samples, Vector256.Create(1e-5)), Vector256<double>.Zero, Pow(samples, exponent));
    }

    private readonly struct SystemGamma(double exponent) : ICurve
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector256<double> Encode(Vector256<double> samples) => Vector256.Min(Pow(Vector256.Abs(samples), exponent), Vector256.Create(1e9));
    }
}
