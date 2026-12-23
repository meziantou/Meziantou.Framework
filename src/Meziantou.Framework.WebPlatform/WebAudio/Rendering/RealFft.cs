namespace Meziantou.Framework.WebPlatform.WebAudio.Rendering;

/// <summary>
/// The fast Fourier transform of real values, computed by a complex transform of half the size. The spectrum of real values
/// is symmetric: only its first half is stored, in <see cref="BinCount"/> complex values. The first bin holds two real
/// values: the bin 0 in its real part, and the bin of the Nyquist frequency in its imaginary part.
/// </summary>
internal sealed class RealFft
{
    private static readonly FftCache<RealFft> Instances = new();

    private readonly Fft _fft;

    // cos(πk/BinCount) and sin(πk/BinCount) for k in [0, BinCount / 2]
    private readonly double[] _cos;
    private readonly double[] _sin;

    private RealFft(int size)
    {
        Size = size;
        BinCount = size / 2;
        _fft = Fft.Get(BinCount);
        _cos = new double[(BinCount / 2) + 1];
        _sin = new double[(BinCount / 2) + 1];
        for (var k = 0; k < _cos.Length; k++)
        {
            var angle = Math.PI * k / BinCount;
            _cos[k] = Math.Cos(angle);
            _sin[k] = Math.Sin(angle);
        }
    }

    /// <summary>The number of real values (a power of two).</summary>
    public int Size { get; }

    /// <summary>The number of complex values of a spectrum: half the size.</summary>
    public int BinCount { get; }

    /// <summary>Gets the transform of a size (a power of two, at least 4).</summary>
    public static RealFft Get(int size) => Instances.GetOrAdd(size, static size => new RealFft(size));

    /// <summary>Computes the spectrum of <see cref="Size"/> values.</summary>
    public void Forward(ReadOnlySpan<double> values, Span<double> real, Span<double> imaginary)
    {
        var count = BinCount;
        values = values[..(2 * count)];
        real = real[..count];
        imaginary = imaginary[..count];

        // The even values are the real parts, and the odd values the imaginary parts
        for (var i = 0; i < real.Length; i++)
        {
            real[i] = values[2 * i];
            imaginary[i] = values[(2 * i) + 1];
        }

        _fft.Transform(real, imaginary, inverse: false);

        // The spectra of the even and of the odd values are the symmetric and the antisymmetric parts of the result
        (real[0], imaginary[0]) = (real[0] + imaginary[0], real[0] - imaginary[0]);
        for (var k = 1; k <= count / 2; k++)
        {
            var m = count - k;
            var evenReal = 0.5 * (real[k] + real[m]);
            var evenImaginary = 0.5 * (imaginary[k] - imaginary[m]);
            var oddReal = 0.5 * (imaginary[k] + imaginary[m]);
            var oddImaginary = 0.5 * (real[m] - real[k]);
            var rotatedReal = (oddReal * _cos[k]) + (oddImaginary * _sin[k]);
            var rotatedImaginary = (oddImaginary * _cos[k]) - (oddReal * _sin[k]);
            real[k] = evenReal + rotatedReal;
            imaginary[k] = evenImaginary + rotatedImaginary;
            real[m] = evenReal - rotatedReal;
            imaginary[m] = rotatedImaginary - evenImaginary;
        }
    }

    /// <summary>Computes the values of a spectrum, multiplied by <see cref="Size"/>. The spectrum is overwritten.</summary>
    public void Inverse(Span<double> real, Span<double> imaginary, Span<double> values)
    {
        var count = BinCount;
        values = values[..(2 * count)];
        real = real[..count];
        imaginary = imaginary[..count];
        (real[0], imaginary[0]) = (real[0] + imaginary[0], real[0] - imaginary[0]);
        for (var k = 1; k <= count / 2; k++)
        {
            var m = count - k;
            var evenReal = real[k] + real[m];
            var evenImaginary = imaginary[k] - imaginary[m];
            var rotatedReal = real[k] - real[m];
            var rotatedImaginary = imaginary[k] + imaginary[m];
            var oddReal = (rotatedReal * _cos[k]) - (rotatedImaginary * _sin[k]);
            var oddImaginary = (rotatedImaginary * _cos[k]) + (rotatedReal * _sin[k]);
            real[k] = evenReal - oddImaginary;
            imaginary[k] = evenImaginary + oddReal;
            real[m] = evenReal + oddImaginary;
            imaginary[m] = oddReal - evenImaginary;
        }

        _fft.Transform(real, imaginary, inverse: true);
        for (var i = 0; i < real.Length; i++)
        {
            values[2 * i] = real[i];
            values[(2 * i) + 1] = imaginary[i];
        }
    }
}
