using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The discrete Fourier transform of a fixed length <c>n</c>, <c>X_k = Σ_j x_j exp(-2πi jk / n)</c>, of complex numbers
/// stored as pairs of doubles (the real part, then the imaginary part), for <see cref="WienerDeconvolver"/>.
/// </summary>
/// <remarks>
/// <para>
/// A length whose prime factors are 2, 3 and 5 only (<see cref="IsSmooth"/>) is transformed by the mixed-radix
/// decimation in time of Cooley and Tukey: the sequence is split into its <c>p</c> interleaved subsequences, transformed
/// recursively out of place, and combined in place by butterflies of radix 4 (taken first), 2, 3 and 5. Any other length
/// is transformed by Bluestein's algorithm: the product <c>jk = (j² + k² - (k - j)²) / 2</c> turns the transform into a
/// convolution with a chirp, computed with transforms of a smooth length at least <c>2 n - 1</c>.
/// </para>
/// <para>
/// The twiddle factors and the chirp come from <see cref="DeterministicAngle"/>, and every operation is a scalar IEEE
/// addition, multiplication or division, without fused multiply-adds: the result is the same on every platform. The
/// tables are rented from the scope of the operation. An instance is used by one thread at a time.
/// </para>
/// </remarks>
internal sealed class FourierTransform : IDisposable
{
    private readonly int[] _factors;
    private readonly int _bluesteinLength;
    private readonly FourierTransform? _inner;
    private PooledBuffer? _buffer;

    /// <summary>Initializes a new instance of the <see cref="FourierTransform"/> class, renting its tables from <paramref name="scope"/>.</summary>
    /// <param name="scope">The scope the tables are charged to.</param>
    /// <param name="length">The length of the transform, positive.</param>
    /// <exception cref="ImageResourceLimitException">The tables exceed a limit.</exception>
    public FourierTransform(AllocationScope scope, int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(length);
        Length = length;
        if (IsSmooth(length))
        {
            _factors = Factor(length);
            _buffer = ResampleWeights.Rent<double>(scope, 2L * length);
            FillTwiddles(Doubles[..(2 * length)], length);
            return;
        }

        // Bluestein: the chirp c_j = exp(-πi j² / n), and the transform of the conjugate chirp b, both lengths of the
        // convolution (b_j and b_{m - j} are conj(c_j)), divided by m, the scale of the inverse transform
        _factors = [];
        var bluesteinLength = GetSmoothLength(checked((2L * length) - 1));
        if (bluesteinLength > int.MaxValue / 2)
            throw new ImageResourceLimitException(ImageResourceLimitKind.LiveAllocationBytes, scope.Limit, bluesteinLength * 2 * sizeof(double));

        _bluesteinLength = (int)bluesteinLength;
        _inner = new FourierTransform(scope, _bluesteinLength);
        try
        {
            _buffer = ResampleWeights.Rent<double>(scope, (2L * length) + (6L * _bluesteinLength));
            var chirp = Chirp;
            for (var j = 0; j < length; j++)
            {
                var square = (long)j * j % (2L * length);
                DeterministicAngle.SinCos(-(double)square / length, out var sin, out var cos);
                chirp[2 * j] = cos;
                chirp[(2 * j) + 1] = sin;
            }

            var work = BluesteinWork;
            work.Clear();
            for (var j = 0; j < length; j++)
            {
                work[2 * j] = chirp[2 * j];
                work[(2 * j) + 1] = -chirp[(2 * j) + 1];
                if (j > 0)
                {
                    work[2 * (_bluesteinLength - j)] = chirp[2 * j];
                    work[(2 * (_bluesteinLength - j)) + 1] = -chirp[(2 * j) + 1];
                }
            }

            var spectrum = BluesteinSpectrum;
            _inner.Forward(work, spectrum);
            var scale = 1d / _bluesteinLength;
            for (var i = 0; i < spectrum.Length; i++)
            {
                spectrum[i] *= scale;
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>Gets the length of the transform.</summary>
    public int Length { get; }

    private Span<double> Doubles => unsafe(MemoryMarshal.Cast<byte, double>((_buffer ?? throw new ObjectDisposedException(nameof(FourierTransform))).Span));

    private Span<double> Twiddles => Doubles[..(2 * Length)];

    private Span<double> Chirp => Doubles[..(2 * Length)];

    private Span<double> BluesteinSpectrum => Doubles.Slice(2 * Length, 2 * _bluesteinLength);

    private Span<double> BluesteinWork => Doubles.Slice((2 * Length) + (2 * _bluesteinLength), 2 * _bluesteinLength);

    private Span<double> BluesteinProduct => Doubles.Slice((2 * Length) + (4 * _bluesteinLength), 2 * _bluesteinLength);

    /// <summary>Gets a value indicating whether the only prime factors of a positive length are 2, 3 and 5.</summary>
    public static bool IsSmooth(long length)
    {
        if (length <= 0)
            return false;

        foreach (var prime in (ReadOnlySpan<int>)[2, 3, 5])
        {
            while (length % prime == 0)
            {
                length /= prime;
            }
        }

        return length == 1;
    }

    /// <summary>Gets the smallest length at least <paramref name="minimum"/> whose only prime factors are 2, 3 and 5.</summary>
    public static long GetSmoothLength(long minimum)
    {
        if (minimum <= 1)
            return 1;

        // Every 2^a 3^b, completed by the smallest power of 5 that reaches the minimum
        var best = long.MaxValue;
        for (long powerOf2 = 1; powerOf2 < best; powerOf2 *= 2)
        {
            for (var powerOf3 = powerOf2; powerOf3 < best; powerOf3 *= 3)
            {
                var candidate = powerOf3;
                while (candidate < minimum)
                {
                    candidate *= 5;
                }

                best = Math.Min(best, candidate);
                if (powerOf3 >= minimum)
                    break;
            }

            if (powerOf2 >= minimum)
                break;
        }

        return best;
    }

    /// <summary>Transforms <see cref="Length"/> complex numbers of <paramref name="input"/> into <paramref name="output"/>, which must not overlap it.</summary>
    public void Forward(ReadOnlySpan<double> input, Span<double> output)
    {
        if (input.Length < 2 * Length || output.Length < 2 * Length)
            throw new ArgumentException("The spans are shorter than the transform.", nameof(input));

        if (Length == 1)
        {
            output[0] = input[0];
            output[1] = input[1];
            return;
        }

        if (_inner is null)
        {
            Transform(input, output, Twiddles, Length, 0, 1, 0, 0, Length);
            return;
        }

        // X_k = c_k Σ_j (x_j c_j) conj(c_{k - j}): the convolution of a = x c with b, by the transforms of length m; its
        // inverse is the conjugate of the transform of the conjugate
        var chirp = Chirp;
        var work = BluesteinWork;
        var product = BluesteinProduct;
        var spectrum = BluesteinSpectrum;
        work.Clear();
        for (var j = 0; j < Length; j++)
        {
            Multiply(input[2 * j], input[(2 * j) + 1], chirp[2 * j], chirp[(2 * j) + 1], out work[2 * j], out work[(2 * j) + 1]);
        }

        _inner.Forward(work, product);
        for (var i = 0; i < _bluesteinLength; i++)
        {
            Multiply(product[2 * i], product[(2 * i) + 1], spectrum[2 * i], spectrum[(2 * i) + 1], out var re, out var im);
            product[2 * i] = re;
            product[(2 * i) + 1] = -im;
        }

        _inner.Forward(product, work);
        for (var k = 0; k < Length; k++)
        {
            Multiply(work[2 * k], -work[(2 * k) + 1], chirp[2 * k], chirp[(2 * k) + 1], out output[2 * k], out output[(2 * k) + 1]);
        }
    }

    public void Dispose()
    {
        _inner?.Dispose();
        _buffer?.Dispose();
        _buffer = null;
    }

    /// <summary>Multiplies two complex numbers.</summary>
    internal static void Multiply(double leftRe, double leftIm, double rightRe, double rightIm, out double re, out double im)
    {
        re = (leftRe * rightRe) - (leftIm * rightIm);
        im = (leftRe * rightIm) + (leftIm * rightRe);
    }

    /// <summary>Gets the factors of a smooth length: as many 4 as possible, then 2, 3 and 5.</summary>
    private static int[] Factor(int length)
    {
        var factors = new List<int>();
        foreach (var radix in (ReadOnlySpan<int>)[4, 2, 3, 5])
        {
            while (length % radix == 0 && length > 1)
            {
                factors.Add(radix);
                length /= radix;
            }
        }

        return [.. factors];
    }

    /// <summary>Sets the twiddle factors <c>exp(-2πi k / n)</c> for <c>k</c> from 0 to <c>n - 1</c>.</summary>
    private static void FillTwiddles(Span<double> twiddles, int length)
    {
        for (var k = 0; k < length; k++)
        {
            DeterministicAngle.SinCos(-2d * k / length, out var sin, out var cos);
            twiddles[2 * k] = cos;
            twiddles[(2 * k) + 1] = sin;
        }
    }

    /// <summary>
    /// Sets <paramref name="count"/> elements of <paramref name="output"/> from <paramref name="outputOffset"/> to the transform
    /// of the elements of <paramref name="input"/> from <paramref name="inputOffset"/>, every <paramref name="stride"/>
    /// elements: a subsequence of the transform of length <paramref name="length"/>, whose twiddle factors are those of
    /// that length, every <paramref name="stride"/>.
    /// </summary>
    private void Transform(ReadOnlySpan<double> input, Span<double> output, ReadOnlySpan<double> twiddles, int length, int outputOffset, int stride, int factor, int inputOffset, int count)
    {
        var radix = _factors[factor];
        var m = count / radix;
        if (m == 1)
        {
            for (var q = 0; q < radix; q++)
            {
                var source = 2 * (inputOffset + (q * stride));
                output[2 * (outputOffset + q)] = input[source];
                output[(2 * (outputOffset + q)) + 1] = input[source + 1];
            }
        }
        else
        {
            for (var q = 0; q < radix; q++)
            {
                Transform(input, output, twiddles, length, outputOffset + (q * m), stride * radix, factor + 1, inputOffset + (q * stride), m);
            }
        }

        var block = output.Slice(2 * outputOffset, 2 * count);
        switch (radix)
        {
            case 2:
                Butterfly2(block, twiddles, stride, m);
                break;
            case 3:
                Butterfly3(block, twiddles, length, stride, m);
                break;
            case 4:
                Butterfly4(block, twiddles, stride, m);
                break;
            case 5:
                Butterfly5(block, twiddles, length, stride, m);
                break;
            default:
                ButterflyGeneric(block, twiddles, length, stride, m, radix);
                break;
        }
    }

    private static void Butterfly2(Span<double> block, ReadOnlySpan<double> twiddles, int stride, int m)
    {
        for (var k = 0; k < m; k++)
        {
            var t = 2 * k * stride;
            var first = 2 * k;
            var second = 2 * (k + m);
            Multiply(block[second], block[second + 1], twiddles[t], twiddles[t + 1], out var re, out var im);
            block[second] = block[first] - re;
            block[second + 1] = block[first + 1] - im;
            block[first] += re;
            block[first + 1] += im;
        }
    }

    private static void Butterfly4(Span<double> block, ReadOnlySpan<double> twiddles, int stride, int m)
    {
        for (var k = 0; k < m; k++)
        {
            var i0 = 2 * k;
            var i1 = 2 * (k + m);
            var i2 = 2 * (k + (2 * m));
            var i3 = 2 * (k + (3 * m));
            Multiply(block[i1], block[i1 + 1], twiddles[2 * k * stride], twiddles[(2 * k * stride) + 1], out var t1Re, out var t1Im);
            Multiply(block[i2], block[i2 + 1], twiddles[4 * k * stride], twiddles[(4 * k * stride) + 1], out var t2Re, out var t2Im);
            Multiply(block[i3], block[i3 + 1], twiddles[6 * k * stride], twiddles[(6 * k * stride) + 1], out var t3Re, out var t3Im);

            // X0 = t0 + t1 + t2 + t3, X1 = (t0 - t2) - i (t1 - t3), X2 = (t0 + t2) - (t1 + t3), X3 = (t0 - t2) + i (t1 - t3)
            var evenSumRe = block[i0] + t2Re;
            var evenSumIm = block[i0 + 1] + t2Im;
            var evenDifferenceRe = block[i0] - t2Re;
            var evenDifferenceIm = block[i0 + 1] - t2Im;
            var oddSumRe = t1Re + t3Re;
            var oddSumIm = t1Im + t3Im;
            var oddDifferenceRe = t1Re - t3Re;
            var oddDifferenceIm = t1Im - t3Im;
            block[i0] = evenSumRe + oddSumRe;
            block[i0 + 1] = evenSumIm + oddSumIm;
            block[i2] = evenSumRe - oddSumRe;
            block[i2 + 1] = evenSumIm - oddSumIm;
            block[i1] = evenDifferenceRe + oddDifferenceIm;
            block[i1 + 1] = evenDifferenceIm - oddDifferenceRe;
            block[i3] = evenDifferenceRe - oddDifferenceIm;
            block[i3 + 1] = evenDifferenceIm + oddDifferenceRe;
        }
    }

    /// <summary>
    /// <see cref="ButterflyGeneric"/> for the radix 3, unrolled: the same multiplications and additions, in the same order,
    /// so the same results. The roots of the outputs are the twiddles 0, r and 2r (r = n / 3) for the second output, 0, 2r
    /// and r for the third one (4r - n).
    /// </summary>
    internal static void Butterfly3(Span<double> block, ReadOnlySpan<double> twiddles, int length, int stride, int m)
    {
        var rootStep = length / 3;
        var oneRe = twiddles[0];
        var oneIm = twiddles[1];
        var rootRe = twiddles[2 * rootStep];
        var rootIm = twiddles[(2 * rootStep) + 1];
        var doubleRootRe = twiddles[4 * rootStep];
        var doubleRootIm = twiddles[(4 * rootStep) + 1];
        for (var k = 0; k < m; k++)
        {
            var i0 = 2 * k;
            var i1 = 2 * (k + m);
            var i2 = 2 * (k + (2 * m));
            var t1 = 2 * k * stride;
            var t2 = 4 * k * stride;
            Multiply(block[i0], block[i0 + 1], twiddles[0], twiddles[1], out var re0, out var im0);
            Multiply(block[i1], block[i1 + 1], twiddles[t1], twiddles[t1 + 1], out var re1, out var im1);
            Multiply(block[i2], block[i2 + 1], twiddles[t2], twiddles[t2 + 1], out var re2, out var im2);

            Multiply(re1, im1, oneRe, oneIm, out var a1, out var b1);
            Multiply(re2, im2, oneRe, oneIm, out var a2, out var b2);
            var out0Re = re0 + a1 + a2;
            var out0Im = im0 + b1 + b2;

            Multiply(re1, im1, rootRe, rootIm, out a1, out b1);
            Multiply(re2, im2, doubleRootRe, doubleRootIm, out a2, out b2);
            var out1Re = re0 + a1 + a2;
            var out1Im = im0 + b1 + b2;

            Multiply(re1, im1, doubleRootRe, doubleRootIm, out a1, out b1);
            Multiply(re2, im2, rootRe, rootIm, out a2, out b2);
            block[i0] = out0Re;
            block[i0 + 1] = out0Im;
            block[i1] = out1Re;
            block[i1 + 1] = out1Im;
            block[i2] = re0 + a1 + a2;
            block[i2 + 1] = im0 + b1 + b2;
        }
    }

    /// <summary>
    /// <see cref="ButterflyGeneric"/> for the radix 5, unrolled: the same multiplications and additions, in the same order,
    /// so the same results. Output s adds the term q times the root <c>(q s mod 5) r</c> (r = n / 5), for q from 1 to 4.
    /// </summary>
    internal static void Butterfly5(Span<double> block, ReadOnlySpan<double> twiddles, int length, int stride, int m)
    {
        var rootStep = length / 5;
        Span<double> roots = stackalloc double[10];
        for (var root = 0; root < 5; root++)
        {
            roots[2 * root] = twiddles[2 * root * rootStep];
            roots[(2 * root) + 1] = twiddles[(2 * root * rootStep) + 1];
        }

        var w0Re = roots[0];
        var w0Im = roots[1];
        var w1Re = roots[2];
        var w1Im = roots[3];
        var w2Re = roots[4];
        var w2Im = roots[5];
        var w3Re = roots[6];
        var w3Im = roots[7];
        var w4Re = roots[8];
        var w4Im = roots[9];
        for (var k = 0; k < m; k++)
        {
            var i0 = 2 * k;
            var i1 = 2 * (k + m);
            var i2 = 2 * (k + (2 * m));
            var i3 = 2 * (k + (3 * m));
            var i4 = 2 * (k + (4 * m));
            Multiply(block[i0], block[i0 + 1], twiddles[0], twiddles[1], out var t0Re, out var t0Im);
            Multiply(block[i1], block[i1 + 1], twiddles[2 * k * stride], twiddles[(2 * k * stride) + 1], out var t1Re, out var t1Im);
            Multiply(block[i2], block[i2 + 1], twiddles[4 * k * stride], twiddles[(4 * k * stride) + 1], out var t2Re, out var t2Im);
            Multiply(block[i3], block[i3 + 1], twiddles[6 * k * stride], twiddles[(6 * k * stride) + 1], out var t3Re, out var t3Im);
            Multiply(block[i4], block[i4 + 1], twiddles[8 * k * stride], twiddles[(8 * k * stride) + 1], out var t4Re, out var t4Im);

            Sum(t0Re, t0Im, t1Re, t1Im, t2Re, t2Im, t3Re, t3Im, t4Re, t4Im, w0Re, w0Im, w0Re, w0Im, w0Re, w0Im, w0Re, w0Im, out var out0Re, out var out0Im);
            Sum(t0Re, t0Im, t1Re, t1Im, t2Re, t2Im, t3Re, t3Im, t4Re, t4Im, w1Re, w1Im, w2Re, w2Im, w3Re, w3Im, w4Re, w4Im, out var out1Re, out var out1Im);
            Sum(t0Re, t0Im, t1Re, t1Im, t2Re, t2Im, t3Re, t3Im, t4Re, t4Im, w2Re, w2Im, w4Re, w4Im, w1Re, w1Im, w3Re, w3Im, out var out2Re, out var out2Im);
            Sum(t0Re, t0Im, t1Re, t1Im, t2Re, t2Im, t3Re, t3Im, t4Re, t4Im, w3Re, w3Im, w1Re, w1Im, w4Re, w4Im, w2Re, w2Im, out var out3Re, out var out3Im);
            Sum(t0Re, t0Im, t1Re, t1Im, t2Re, t2Im, t3Re, t3Im, t4Re, t4Im, w4Re, w4Im, w3Re, w3Im, w2Re, w2Im, w1Re, w1Im, out var out4Re, out var out4Im);
            block[i0] = out0Re;
            block[i0 + 1] = out0Im;
            block[i1] = out1Re;
            block[i1 + 1] = out1Im;
            block[i2] = out2Re;
            block[i2 + 1] = out2Im;
            block[i3] = out3Re;
            block[i3 + 1] = out3Im;
            block[i4] = out4Re;
            block[i4 + 1] = out4Im;
        }

        // t0 + t1 a + t2 b + t3 c + t4 d, added from the left
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static void Sum(double t0Re, double t0Im, double t1Re, double t1Im, double t2Re, double t2Im, double t3Re, double t3Im, double t4Re, double t4Im, double aRe, double aIm, double bRe, double bIm, double cRe, double cIm, double dRe, double dIm, out double re, out double im)
        {
            re = t0Re;
            im = t0Im;
            Multiply(t1Re, t1Im, aRe, aIm, out var termRe, out var termIm);
            re += termRe;
            im += termIm;
            Multiply(t2Re, t2Im, bRe, bIm, out termRe, out termIm);
            re += termRe;
            im += termIm;
            Multiply(t3Re, t3Im, cRe, cIm, out termRe, out termIm);
            re += termRe;
            im += termIm;
            Multiply(t4Re, t4Im, dRe, dIm, out termRe, out termIm);
            re += termRe;
            im += termIm;
        }
    }

    /// <summary>A butterfly of any radix, in <c>radix²</c> multiplications per group: the reference of <see cref="Butterfly3"/> and <see cref="Butterfly5"/>.</summary>
    internal static void ButterflyGeneric(Span<double> block, ReadOnlySpan<double> twiddles, int length, int stride, int m, int radix)
    {
        Span<double> terms = stackalloc double[2 * 5];
        var rootStep = length / radix;
        for (var k = 0; k < m; k++)
        {
            // t_q = F_q W^(q k), then X_s = Σ_q t_q W_radix^(q s), the roots of the radix being every n / radix twiddle
            for (var q = 0; q < radix; q++)
            {
                var index = 2 * (k + (q * m));
                var t = 2 * q * k * stride;
                Multiply(block[index], block[index + 1], twiddles[t], twiddles[t + 1], out terms[2 * q], out terms[(2 * q) + 1]);
            }

            for (var s = 0; s < radix; s++)
            {
                var re = terms[0];
                var im = terms[1];
                var root = 0;
                for (var q = 1; q < radix; q++)
                {
                    root += s * rootStep;
                    if (root >= length)
                    {
                        root -= length;
                    }

                    Multiply(terms[2 * q], terms[(2 * q) + 1], twiddles[2 * root], twiddles[(2 * root) + 1], out var termRe, out var termIm);
                    re += termRe;
                    im += termIm;
                }

                var index = 2 * (k + (s * m));
                block[index] = re;
                block[index + 1] = im;
            }
        }
    }
}
