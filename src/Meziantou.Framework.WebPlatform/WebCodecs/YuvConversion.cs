using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.WebCodecs;

/// <summary>
/// The conversion of YUV samples to 8-bit RGB, with the matrix and the range of a color space. The planes of 8 bits are
/// converted with fixed-point operations, on several pixels at once, and give exactly the values of
/// <see cref="Convert(int, int, int)"/>.
/// </summary>
internal sealed class YuvConversion
{
    // A sample is computed with 21 fractional bits: the largest intermediate value (less than 1024 in absolute value) fits
    // in 32 bits
    private const int FractionalBits = 21;
    private const int Half = 1 << (FractionalBits - 1);
    private const int FractionMask = (1 << FractionalBits) - 1;

    // The coefficients and the bias are rounded to half a unit, so a value differs from the exact one by at most
    // (255 + 128 + 128 + 1) / 2 = 256 units. The values closer than that to the limit between two integers are computed again
    // with floating-point operations
    private const int MaxError = 260;

    private readonly bool _isRgb;
    private readonly bool _fullRange;
    private readonly int _scale;
    private readonly int _maxValue;
    private readonly double _kr;
    private readonly double _kg;
    private readonly double _kb;

    // The fixed-point coefficients of the samples of 8 bits
    private readonly int _luma;
    private readonly int _redCr;
    private readonly int _greenCb;
    private readonly int _greenCr;
    private readonly int _blueCb;
    private readonly int _bias;

    public YuvConversion(VideoColorSpace colorSpace, int bitDepth)
    {
        _scale = 1 << (bitDepth - 8);
        _maxValue = (1 << bitDepth) - 1;
        _fullRange = colorSpace.FullRange == true;
        (_kr, _kb) = colorSpace.Matrix switch
        {
            VideoMatrixCoefficients.Bt470bg or VideoMatrixCoefficients.Smpte170m => (0.299, 0.114),
            VideoMatrixCoefficients.Bt2020Ncl => (0.2627, 0.0593),
            _ => (0.2126, 0.0722),
        };
        _kg = 1 - _kr - _kb;
        _isRgb = colorSpace.Matrix == VideoMatrixCoefficients.Rgb;

        var luma = _fullRange ? 1 : 255 / 219d;
        var chroma = _fullRange ? 1 : 255 / 224d;
        _luma = ToFixed(luma);
        _redCr = ToFixed(2 * (1 - _kr) * chroma);
        _blueCb = ToFixed(2 * (1 - _kb) * chroma);
        _greenCb = ToFixed(-2 * _kb * (1 - _kb) / _kg * chroma);
        _greenCr = ToFixed(-2 * _kr * (1 - _kr) / _kg * chroma);
        _bias = ToFixed(_fullRange ? 0 : -16 * luma) + Half;

        static int ToFixed(double value) => (int)Math.Round(value * (1 << FractionalBits), MidpointRounding.ToEven);
    }

    /// <summary>Whether <see cref="ConvertRow"/> can be used: the samples have 8 bits, and are not RGB samples.</summary>
    public bool SupportsRows => _scale == 1 && !_isRgb;

    /// <summary>Converts the samples of a pixel.</summary>
    public (byte R, byte G, byte B) Convert(int luma, int cb, int cr)
    {
        // The planes are G, B and R
        if (_isRgb)
            return (ToByte(cr / (double)_maxValue), ToByte(luma / (double)_maxValue), ToByte(cb / (double)_maxValue));

        double y;
        double u;
        double v;
        if (_fullRange)
        {
            y = luma / (double)_maxValue;
            u = (cb - (128 * _scale)) / (double)_maxValue;
            v = (cr - (128 * _scale)) / (double)_maxValue;
        }
        else
        {
            y = (luma - (16 * _scale)) / (219d * _scale);
            u = (cb - (128 * _scale)) / (224d * _scale);
            v = (cr - (128 * _scale)) / (224d * _scale);
        }

        var r = y + (2 * (1 - _kr) * v);
        var b = y + (2 * (1 - _kb) * u);
        var g = (y - (_kr * r) - (_kb * b)) / _kg;
        return (ToByte(r), ToByte(g), ToByte(b));
    }

    public static byte ToByte(double value) => (byte)Math.Clamp(Math.Round(value * 255, MidpointRounding.AwayFromZero), 0, 255);

    /// <summary>Computes the parts of the red, green and blue samples that come from the chroma samples of a row of pixels (and the bias of the samples).</summary>
    /// <param name="cb">The blue chroma samples: one every <paramref name="step"/> bytes.</param>
    /// <param name="cr">The red chroma samples: one every <paramref name="step"/> bytes.</param>
    /// <param name="step">1 when each plane has one component, 2 when the components are interleaved.</param>
    /// <param name="terms">The terms of each chroma sample.</param>
    public void ComputeChromaTerms(ReadOnlySpan<byte> cb, ReadOnlySpan<byte> cr, int step, ChromaTerms terms)
    {
        var red = terms.Red.AsSpan();
        var green = terms.Green.AsSpan(0, red.Length);
        var blue = terms.Blue.AsSpan(0, red.Length);
        var offset = 0;
        for (var i = 0; i < red.Length; i++)
        {
            var u = cb[offset] - 128;
            var v = cr[offset] - 128;
            red[i] = _bias + (_redCr * v);
            green[i] = _bias + (_greenCb * u) + (_greenCr * v);
            blue[i] = _bias + (_blueCb * u);
            offset += step;
        }
    }

    /// <summary>Converts a row of pixels to RGBA.</summary>
    /// <param name="luma">The luma samples of the pixels.</param>
    /// <param name="alpha">The alpha samples of the pixels, or an empty span for opaque pixels.</param>
    /// <param name="cb">The blue chroma samples given to <see cref="ComputeChromaTerms"/>.</param>
    /// <param name="cr">The red chroma samples given to <see cref="ComputeChromaTerms"/>.</param>
    /// <param name="step">The step of the chroma samples given to <see cref="ComputeChromaTerms"/>.</param>
    /// <param name="terms">The terms of the chroma samples.</param>
    /// <param name="chromaShift">1 when two consecutive pixels share their chroma samples, 0 otherwise.</param>
    /// <param name="output">The pixels.</param>
    public void ConvertRow(ReadOnlySpan<byte> luma, ReadOnlySpan<byte> alpha, ReadOnlySpan<byte> cb, ReadOnlySpan<byte> cr, int step, ChromaTerms terms, int chromaShift, Span<byte> output)
    {
        var x = 0;
        if (Vector128.IsHardwareAccelerated && BitConverter.IsLittleEndian)
        {
            var pixels = unsafe(MemoryMarshal.Cast<byte, int>(output));
            for (; x <= luma.Length - 8; x += 8)
            {
                var samples = Vector128.WidenLower(Vector128.CreateScalar(BinaryPrimitives.ReadUInt64LittleEndian(luma[x..])).AsByte());
                var (lower, upper) = Vector128.Widen(samples);
                var alphaLower = Vector128.Create(255u);
                var alphaUpper = alphaLower;
                if (!alpha.IsEmpty)
                {
                    (alphaLower, alphaUpper) = Vector128.Widen(Vector128.WidenLower(Vector128.CreateScalar(BinaryPrimitives.ReadUInt64LittleEndian(alpha[x..])).AsByte()));
                }

                Vector128<int> redLower, redUpper, greenLower, greenUpper, blueLower, blueUpper;
                if (chromaShift == 1)
                {
                    (redLower, redUpper) = Duplicate(Vector128.Create(terms.Red.AsSpan(x >> 1, 4)));
                    (greenLower, greenUpper) = Duplicate(Vector128.Create(terms.Green.AsSpan(x >> 1, 4)));
                    (blueLower, blueUpper) = Duplicate(Vector128.Create(terms.Blue.AsSpan(x >> 1, 4)));
                }
                else
                {
                    redLower = Vector128.Create(terms.Red.AsSpan(x, 4));
                    redUpper = Vector128.Create(terms.Red.AsSpan(x + 4, 4));
                    greenLower = Vector128.Create(terms.Green.AsSpan(x, 4));
                    greenUpper = Vector128.Create(terms.Green.AsSpan(x + 4, 4));
                    blueLower = Vector128.Create(terms.Blue.AsSpan(x, 4));
                    blueUpper = Vector128.Create(terms.Blue.AsSpan(x + 4, 4));
                }

                var uncertain = Vector128<uint>.Zero;
                ConvertPixels(lower.AsInt32() * _luma, redLower, greenLower, blueLower, alphaLower, ref uncertain).CopyTo(pixels[x..]);
                ConvertPixels(upper.AsInt32() * _luma, redUpper, greenUpper, blueUpper, alphaUpper, ref uncertain).CopyTo(pixels[(x + 4)..]);
                if (uncertain != Vector128<uint>.Zero)
                {
                    ConvertPixelsExactly(x, x + 8, luma, alpha, cb, cr, step, chromaShift, output);
                }
            }
        }

        for (; x < luma.Length; x++)
        {
            var y = luma[x] * _luma;
            var chroma = x >> chromaShift;
            var r = y + terms.Red[chroma];
            var g = y + terms.Green[chroma];
            var b = y + terms.Blue[chroma];
            if (IsUncertain(r) || IsUncertain(g) || IsUncertain(b))
            {
                ConvertPixelsExactly(x, x + 1, luma, alpha, cb, cr, step, chromaShift, output);
                continue;
            }

            var pixel = output.Slice(x * 4, 4);
            pixel[0] = (byte)Math.Clamp(r >> FractionalBits, 0, 255);
            pixel[1] = (byte)Math.Clamp(g >> FractionalBits, 0, 255);
            pixel[2] = (byte)Math.Clamp(b >> FractionalBits, 0, 255);
            pixel[3] = alpha.IsEmpty ? (byte)255 : alpha[x];
        }

        static bool IsUncertain(int value) => ((value + MaxError) & FractionMask) < 2 * MaxError;

        static (Vector128<int> Lower, Vector128<int> Upper) Duplicate(Vector128<int> value)
            => (Vector128.Shuffle(value, Vector128.Create(0, 0, 1, 1)), Vector128.Shuffle(value, Vector128.Create(2, 2, 3, 3)));

        static Vector128<int> ConvertPixels(Vector128<int> y, Vector128<int> red, Vector128<int> green, Vector128<int> blue, Vector128<uint> alpha, ref Vector128<uint> uncertain)
        {
            var r = y + red;
            var g = y + green;
            var b = y + blue;
            uncertain |= GetUncertain(r) | GetUncertain(g) | GetUncertain(b);
            return ToSample(r) | (ToSample(g) << 8) | (ToSample(b) << 16) | (alpha.AsInt32() << 24);
        }

        static Vector128<uint> GetUncertain(Vector128<int> value)
            => Vector128.LessThan((value + Vector128.Create(MaxError)) & Vector128.Create(FractionMask), Vector128.Create(2 * MaxError)).AsUInt32();

        static Vector128<int> ToSample(Vector128<int> value)
            => Vector128.Min(Vector128.Max(value >> FractionalBits, Vector128<int>.Zero), Vector128.Create(255));
    }

    /// <summary>Converts the pixels of a row in [<paramref name="start"/>, <paramref name="end"/>) with floating-point operations.</summary>
    private void ConvertPixelsExactly(int start, int end, ReadOnlySpan<byte> luma, ReadOnlySpan<byte> alpha, ReadOnlySpan<byte> cb, ReadOnlySpan<byte> cr, int step, int chromaShift, Span<byte> output)
    {
        for (var x = start; x < end; x++)
        {
            var chroma = (x >> chromaShift) * step;
            var (r, g, b) = Convert(luma[x], cb[chroma], cr[chroma]);
            var pixel = output.Slice(x * 4, 4);
            pixel[0] = r;
            pixel[1] = g;
            pixel[2] = b;
            pixel[3] = alpha.IsEmpty ? (byte)255 : alpha[x];
        }
    }

    /// <summary>The fixed-point terms of the red, green and blue samples for each chroma sample of a row.</summary>
    public sealed class ChromaTerms(int length)
    {
        public int[] Red { get; } = new int[length];

        public int[] Green { get; } = new int[length];

        public int[] Blue { get; } = new int[length];
    }
}
