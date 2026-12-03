using System.Collections.Concurrent;
using System.Numerics;

namespace Meziantou.Framework.WebPlatform.WebAudio.Rendering;

/// <summary>
/// A radix-2 complex fast Fourier transform (iterative Cooley-Tukey), in double precision: the forward transform computes
/// <c>X[k] = sum x[n] e^(-2πikn/N)</c>, and the inverse transform <c>x[n] = sum X[k] e^(2πikn/N)</c> (not scaled by 1/N).
/// </summary>
internal sealed class Fft
{
    private static readonly ConcurrentDictionary<int, Fft> Instances = new();

    private readonly int[] _bitReversed;

    // The twiddle factors of each stage, contiguous: the stage that combines transforms of half points uses the half values
    // from index half - 1, cos(2πk/(2 half)) and ∓sin(2πk/(2 half)) for k in [0, half)
    private readonly double[] _cos;
    private readonly double[] _forwardSin;
    private readonly double[] _inverseSin;

    private Fft(int size)
    {
        Size = size;
        var bits = BitOperations.Log2((uint)size);
        _bitReversed = new int[size];
        for (var i = 0; i < size; i++)
        {
            var reversed = 0;
            var value = i;
            for (var b = 0; b < bits; b++)
            {
                reversed = (reversed << 1) | (value & 1);
                value >>= 1;
            }

            _bitReversed[i] = reversed;
        }

        var cos = new double[size / 2];
        var sin = new double[size / 2];
        for (var i = 0; i < size / 2; i++)
        {
            var angle = 2 * Math.PI * i / size;
            cos[i] = Math.Cos(angle);
            sin[i] = Math.Sin(angle);
        }

        _cos = new double[size - 1];
        _forwardSin = new double[size - 1];
        _inverseSin = new double[size - 1];
        for (var half = 1; half < size; half <<= 1)
        {
            var step = size / (2 * half);
            for (var k = 0; k < half; k++)
            {
                _cos[half - 1 + k] = cos[k * step];
                _forwardSin[half - 1 + k] = -sin[k * step];
                _inverseSin[half - 1 + k] = sin[k * step];
            }
        }
    }

    /// <summary>The number of points of the transform (a power of two).</summary>
    public int Size { get; }

    /// <summary>Gets the transform of a size (a power of two, at least 2).</summary>
    public static Fft Get(int size)
    {
        if (size < 2 || !BitOperations.IsPow2(size))
            throw new ArgumentOutOfRangeException(nameof(size), size, "The size of the FFT must be a power of two");

        return Instances.GetOrAdd(size, static size => new Fft(size));
    }

    /// <summary>Transforms the complex values in place (the first <see cref="Size"/> values of the spans).</summary>
    public void Transform(Span<double> real, Span<double> imaginary, bool inverse)
    {
        var n = Size;
        real = real[..n];
        imaginary = imaginary[..n];
        for (var i = 0; i < n; i++)
        {
            var j = _bitReversed[i];
            if (j > i)
            {
                (real[i], real[j]) = (real[j], real[i]);
                (imaginary[i], imaginary[j]) = (imaginary[j], imaginary[i]);
            }
        }

        var cos = _cos;
        var sin = inverse ? _inverseSin : _forwardSin;
        var half = 1;
        for (; half < n && half < Vector<double>.Count; half <<= 1)
        {
            for (var start = 0; start < n; start += 2 * half)
            {
                for (var k = 0; k < half; k++)
                {
                    var wr = cos[half - 1 + k];
                    var wi = sin[half - 1 + k];
                    var a = start + k;
                    var b = a + half;
                    var xr = (real[b] * wr) - (imaginary[b] * wi);
                    var xi = (real[b] * wi) + (imaginary[b] * wr);
                    real[b] = real[a] - xr;
                    imaginary[b] = imaginary[a] - xi;
                    real[a] += xr;
                    imaginary[a] += xi;
                }
            }
        }

        // The same operations on vectors of consecutive butterflies (not fused: the results are the same)
        ref var r = ref real[0];
        ref var m = ref imaginary[0];
        for (; half < n; half <<= 1)
        {
            ref var c = ref cos[half - 1];
            ref var s = ref sin[half - 1];
            for (var start = 0; start < n; start += 2 * half)
            {
                for (var k = 0; k < half; k += Vector<double>.Count)
                {
                    // half is a multiple of the vector size, and start + k + half + Count <= n: the accesses stay within the spans
                    var a = (nuint)(start + k);
                    var b = a + (nuint)half;
                    var wr = unsafe(Vector.LoadUnsafe(ref c, (nuint)k));
                    var wi = unsafe(Vector.LoadUnsafe(ref s, (nuint)k));
                    var br = unsafe(Vector.LoadUnsafe(ref r, b));
                    var bi = unsafe(Vector.LoadUnsafe(ref m, b));
                    var xr = (br * wr) - (bi * wi);
                    var xi = (br * wi) + (bi * wr);
                    var ar = unsafe(Vector.LoadUnsafe(ref r, a));
                    var ai = unsafe(Vector.LoadUnsafe(ref m, a));
                    unsafe
                    {
                        (ar - xr).StoreUnsafe(ref r, b);
                        (ai - xi).StoreUnsafe(ref m, b);
                        (ar + xr).StoreUnsafe(ref r, a);
                        (ai + xi).StoreUnsafe(ref m, a);
                    }
                }
            }
        }
    }
}
