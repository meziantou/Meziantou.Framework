using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Converts the rows of the decoded planes of an image of the HEIF family to the pixel layout that the decoder hands to the
/// frame sink: chroma upsampling, the matrix coefficients and the sample range of ITU-T H.273, and the scaling of 10-bit
/// to 16-bit samples to 16 bits.
/// </summary>
/// <remarks>
/// <para>
/// The codec specifications define the decoded planes exactly, not their conversion to R'G'B'. The conversion of the library
/// is integer only, so that it is identical on every platform:
/// </para>
/// <list type="bullet">
/// <item><description>
/// Subsampled chroma is upsampled at the precision of the planes with a triangle filter: centered samples (9, 3, 3, 1 over 16)
/// unless the bitstream signals vertically or co-located samples; the samples of the edges are replicated. The chroma
/// samples of a 4:2:2 image are centered between two luma samples, or at the position of the first one when the bitstream
/// says so (HEVC).
/// </description></item>
/// <item><description>
/// A matrix is applied with coefficients rounded to 16 fractional bits, which include the scaling of the limited or full range
/// to the full range of the output: 0 to 255 for 8-bit planes without deeper alpha, otherwise 0 to 65535. Each component is
/// rounded once. The coefficients of the chromaticity-derived matrix (12) are the exact KR and KB of the color
/// primaries, computed as fractions from the chromaticities of ITU-T H.273, and the SMPTE ST 2085 matrix (11) uses its
/// two constants as the decimal numbers that the recommendation gives.
/// </description></item>
/// <item><description>
/// The constant luminance coefficients (10 and 13) and ICtCp (14) are not a matrix of the coded samples: they go through
/// the transfer characteristics that the file declares (<see cref="CicpTransfer"/>), in double precision. The result
/// is the nearest sample to the exact value, except within about a billionth of a rounding boundary, where the last
/// bit of the power functions of the platform decides: unlike the other conversions, it is not guaranteed to be
/// identical on every platform. The R'G'B' samples that are produced stay encoded with those transfer characteristics.
/// </description></item>
/// <item><description>
/// Samples that are not matrixed (monochrome, identity matrix and alpha in full range) are scaled by
/// <c>(v * outputMax + max / 2) / max</c>, which is exactly reversible.
/// </description></item>
/// <item><description>
/// Colors that are multiplied by the alpha of their pixel (premultiplied alpha) are divided by it once they are
/// converted: <c>min(outputMax, (c * outputMax + a / 2) / a)</c>, a division rounded to nearest whose result is clipped
/// when the color is above its alpha. A fully transparent pixel is transparent black (its color was multiplied by
/// zero), and an opaque pixel is unchanged.
/// </description></item>
/// </list>
/// </remarks>
internal sealed class HeifYuvConverter
{
    private const long One = 1L << 16;
    private const long Half = 1L << 15;

    private readonly PixelFormat _layout;
    private readonly int _outputMax;
    private readonly bool _monochrome;
    private readonly int _matrix;
    private readonly int _subX;
    private readonly int _subY;
    private readonly int _chromaSamplePosition;
    private readonly int _max;
    private readonly bool _fullRange;
    private readonly int _yOffset;
    private readonly int _cOffset;
    private readonly long _cY;
    private readonly long _cRV;
    private readonly long _cGU;
    private readonly long _cGV;
    private readonly long _cBU;
    private readonly long _cC;
    private readonly long _cYR;
    private readonly long _cYB;
    private readonly int _alphaMax;
    private readonly int _alphaBitDepth;
    private readonly bool _alphaFullRange;
    private readonly int _alphaOffset;
    private readonly long _cAlpha;
    private readonly bool _isPremultiplied;

    // The conversions that go through the transfer characteristics: the code point, the weights of the luminance, the
    // extents of the chroma of constant luminance, and the matrices of ICtCp
    private readonly bool _usesTransfer;
    private readonly byte _transfer;
    private readonly double _yScale;
    private readonly double _cScale;
    private readonly double _kr;
    private readonly double _kg;
    private readonly double _kb;
    private readonly double _nb;
    private readonly double _pb;
    private readonly double _nr;
    private readonly double _pr;
    private readonly double[]? _ictcpToLms;
    private readonly double[]? _lmsToRgb;

    // The rows that the vector path converts, with the chroma coefficients of each component: every product and every sum
    // of the conversion is proven at construction to fit in 32 bits
    private readonly VectorKind _vectorKind;
    private readonly int _cbR;
    private readonly int _crR;
    private readonly int _cbG;
    private readonly int _crG;
    private readonly int _cbB;
    private readonly int _crB;

    // The output maximum is q * alphaMax + r (ConvertWideAlpha)
    private readonly int _alphaQuotient;
    private readonly int _alphaRemainder;

    /// <summary>Creates the converter of an image.</summary>
    /// <param name="binding">The format of the file, which errors report.</param>
    /// <param name="color">The sample format of the color image.</param>
    /// <param name="matrixCoefficients">The matrix coefficients code point that applies to the image.</param>
    /// <param name="fullRange">Whether the samples of the color image use the full range.</param>
    /// <param name="alpha">The sample format of the alpha plane, or <see langword="null"/> for an opaque image.</param>
    /// <param name="layout">The pixel layout of the rows to produce.</param>
    /// <param name="isPremultiplied">Whether the color samples are multiplied by the alpha of their pixel: the pixels that are produced are not.</param>
    /// <param name="colorPrimaries">The color primaries code point that applies to the image, which the chromaticity-derived matrix coefficients need.</param>
    /// <param name="transferCharacteristics">The transfer characteristics code point that applies to the image, which the constant luminance and ICtCp matrix coefficients need.</param>
    /// <exception cref="UnsupportedImageFeatureException">The matrix coefficients are not supported.</exception>
    /// <exception cref="InvalidImageContentException">The identity matrix is used with subsampled chroma.</exception>
    public HeifYuvConverter(HeifCodecBinding binding, in HeifBitstreamFormat color, int matrixCoefficients, bool fullRange, HeifBitstreamFormat? alpha, PixelFormat layout, bool isPremultiplied = false, int colorPrimaries = Av1Constants.CpUnspecified, int transferCharacteristics = Av1Constants.TcUnspecified)
    {
        _layout = layout;
        _isPremultiplied = isPremultiplied && alpha is not null;
        _outputMax = layout is PixelFormat.Rgba64 or PixelFormat.Gray16 ? 65535 : 255;
        _monochrome = color.IsMonochrome;
        _matrix = matrixCoefficients;
        _subX = color.SubsamplingX;
        _subY = color.SubsamplingY;
        _chromaSamplePosition = color.ChromaSamplePosition;
        _fullRange = fullRange;
        var bitDepth = color.BitDepth;
        _max = (1 << bitDepth) - 1;
        _cOffset = 1 << (bitDepth - 1);
        long yRange;
        long cRange;
        if (fullRange)
        {
            yRange = _max;
            cRange = _max;
        }
        else
        {
            _yOffset = 16 << (bitDepth - 8);
            yRange = 219L << (bitDepth - 8);
            cRange = 224L << (bitDepth - 8);
        }

        EnsureSupported(binding, matrixCoefficients, _monochrome, _subX, _subY, colorPrimaries, transferCharacteristics);
        _cY = RoundedDivide(_outputMax * One, yRange);
        _cC = RoundedDivide(_outputMax * One, cRange);
        if (!_monochrome && matrixCoefficients is Av1Constants.McBt2020Cl or Av1Constants.McChromatCl or Av1Constants.McIctcp)
        {
            _usesTransfer = true;
            _transfer = (byte)transferCharacteristics;
            _yScale = 1.0 / yRange;
            _cScale = 1.0 / cRange;
            if (matrixCoefficients is Av1Constants.McIctcp)
            {
                // ITU-T H.273, MatrixCoefficients 14 (Rec. ITU-R BT.2100): L, M and S from linear R, G and B, then I, CT and
                // CP from L', M' and S', with the coefficients of the transfer characteristics (PQ or HLG), over 4096
                ReadOnlySpan<double> rgbToLms = [1688, 2146, 262, 683, 2951, 462, 99, 309, 3688];
                ReadOnlySpan<double> lmsToIctcp = transferCharacteristics is CicpTransfer.Hlg
                    ? [2048, 2048, 0, 3625, -7465, 3840, 9500, -9212, -288]
                    : [2048, 2048, 0, 6610, -13613, 7003, 17933, -17390, -543];
                _lmsToRgb = Invert(rgbToLms);
                _ictcpToLms = Invert(lmsToIctcp);
            }
            else
            {
                // ITU-T H.273, MatrixCoefficients 10 and 13: E'Y is the transfer characteristics function of the luminance
                // KR R + KG G + KB B, and the chroma is E'B - E'Y and E'R - E'Y over twice its extent, which is not the
                // same on both sides of zero: NB = (1 - KB)', PB = 1 - KB', NR = (1 - KR)' and PR = 1 - KR'
                var (kr, kb, d) = matrixCoefficients is Av1Constants.McBt2020Cl ? ((BigInteger)2627, (BigInteger)593, (BigInteger)10000) : GetChromaticityDerivedWeights(binding, colorPrimaries);
                _kr = (double)kr / (double)d;
                _kb = (double)kb / (double)d;
                _kg = 1 - _kr - _kb;
                _nb = CicpTransfer.Encode(_transfer, 1 - _kb);
                _pb = 1 - CicpTransfer.Encode(_transfer, _kb);
                _nr = CicpTransfer.Encode(_transfer, 1 - _kr);
                _pr = 1 - CicpTransfer.Encode(_transfer, _kr);
            }
        }
        else if (!_monochrome && matrixCoefficients is Av1Constants.McSmpte2085)
        {
            // ITU-T H.273, MatrixCoefficients 11: E'Y = E'G, E'PB = (0.986566 E'B - E'Y) / 2 and
            // E'PR = (E'R - 0.991902 E'Y) / 2, so G = Y, B = (Y + 2 PB) / 0.986566 and R = 0.991902 Y + 2 PR
            const long Million = 1_000_000;
            const long C1 = 986_566;
            const long C2 = 991_902;
            _cYB = RoundedDivide((Int128)_outputMax * One * Million, (Int128)C1 * yRange);
            _cBU = RoundedDivide((Int128)_outputMax * One * 2 * Million, (Int128)C1 * cRange);
            _cYR = RoundedDivide((Int128)_outputMax * One * C2, (Int128)Million * yRange);
            _cRV = RoundedDivide((Int128)_outputMax * One * 2, cRange);
        }
        else if (!_monochrome)
        {
            // KR and KB of the matrix coefficients, as fractions: over 10000 for the ones that ITU-T H.273 gives as decimal
            // numbers (table 4), and the exact values that the chromaticities of the color primaries give for the
            // chromaticity-derived matrix
            (BigInteger Kr, BigInteger Kb, BigInteger Denominator)? weights = matrixCoefficients switch
            {
                Av1Constants.McBt709 => (2126, 722, 10000),
                Av1Constants.McFcc => (3000, 1100, 10000),
                Av1Constants.McBt470BG or Av1Constants.McBt601 or Av1Constants.McUnspecified => (2990, 1140, 10000),
                Av1Constants.McSmpte240 => (2120, 870, 10000),
                Av1Constants.McBt2020Ncl => (2627, 593, 10000),
                Av1Constants.McChromatNcl => GetChromaticityDerivedWeights(binding, colorPrimaries),
                Av1Constants.McIdentity or Av1Constants.McSmpteYcgco => null,
                _ => throw binding.Unsupported($"The matrix coefficients {matrixCoefficients} of the {binding.Name} image are not supported.", "matrix coefficients"),
            };

            if (weights is var (kr, kb, d))
            {
                var kg = d - kr - kb;
                BigInteger scale = (BigInteger)_outputMax * One * 2;
                _cRV = RoundedDivide(scale * (d - kr), d * cRange);
                _cBU = RoundedDivide(scale * (d - kb), d * cRange);
                _cGU = RoundedDivide(scale * kb * (d - kb), d * kg * cRange);
                _cGV = RoundedDivide(scale * kr * (d - kr), d * kg * cRange);
            }
        }

        if (alpha is { } alphaFormat)
        {
            _alphaMax = (1 << alphaFormat.BitDepth) - 1;
            _alphaBitDepth = alphaFormat.BitDepth;
            _alphaQuotient = _outputMax / _alphaMax;
            _alphaRemainder = _outputMax % _alphaMax;

            // An alpha plane uses the full range (ISO/IEC 23000-22, section 7.3.5.2): only a plane that states the
            // limited range is expanded, not one whose codec infers that range from the absence of a description
            _alphaFullRange = alphaFormat.FullRange || !alphaFormat.IsRangeSignaled;
            if (!_alphaFullRange)
            {
                _alphaOffset = 16 << (alphaFormat.BitDepth - 8);
                _cAlpha = RoundedDivide(_outputMax * One, 219L << (alphaFormat.BitDepth - 8));
            }
        }

        _vectorKind = GetVectorKind(alpha is not null);
        if (_vectorKind is VectorKind.Matrix or VectorKind.WideMatrix)
        {
            // U is Cg and V is Co for YCgCo
            (_cbR, _crR, _cbG, _crG, _cbB, _crB) = _matrix is Av1Constants.McSmpteYcgco
                ? ((int)-_cC, (int)_cC, (int)_cC, 0, (int)-_cC, (int)-_cC)
                : (0, (int)_cRV, (int)-_cGU, (int)-_cGV, (int)_cBU, 0);
        }
    }

    // The kinds of rows of ConvertRowVector and ConvertRowVectorWide
    private enum VectorKind
    {
        None,
        Monochrome,
        Identity,
        Matrix,
        WideMatrix,
    }

    // The alpha conversions of ConvertRowVectorWideAlpha
    private enum AlphaKind
    {
        Copy,
        FullRange,
        LimitedRange,
    }

    // The vector paths convert with the integer operations of the scalar path, when every product and every sum of the
    // conversion fits in 32 bits: ConvertRowVector produces 8-bit pixels (Gray8, Rgb24 and Rgba32), from samples of 8 bits for
    // a monochrome image and an alpha plane, which are copied in full range; ConvertRowVectorWide and ConvertRowVectorWideAlpha
    // produce Rgba64 pixels of a matrix, with alpha planes of any bit depth. The decoders produce 8-bit pixels only when every
    // plane has 8 bits: the 8-bit pixels of deeper alpha planes are left to the scalar path, whose test would cost the vector
    // path of 8-bit alpha planes about 3%
    private VectorKind GetVectorKind(bool hasAlpha)
    {
        if (_isPremultiplied || _usesTransfer || (hasAlpha && !CanConvertAlphaVector()))
            return VectorKind.None;

        // The largest magnitudes of a centered luma and chroma sample
        long lumaMagnitude = Math.Max(_yOffset, _max - _yOffset);
        long chromaMagnitude = Math.Max(_cOffset, _max - _cOffset);
        if (_outputMax is not 255)
            return GetWideVectorKind(lumaMagnitude, chromaMagnitude);

        if ((_monochrome && _max is not 255) || (hasAlpha && _alphaMax is not 255))
            return VectorKind.None;

        const long Limit = int.MaxValue - Half;
        if (Math.Abs(_cY) * lumaMagnitude > Limit)
            return VectorKind.None;

        if (_monochrome)
            return _layout is PixelFormat.Gray8 or PixelFormat.Rgba32 ? VectorKind.Monochrome : VectorKind.None;

        if (_layout is not (PixelFormat.Rgb24 or PixelFormat.Rgba32) || _matrix is Av1Constants.McSmpte2085)
            return VectorKind.None;

        // The identity matrix converts each plane as a monochrome image (lossless RGB images)
        if (_matrix is Av1Constants.McIdentity)
            return _max is 255 ? VectorKind.Identity : VectorKind.None;

        // Each component adds at most two chroma products to the luma
        var chroma = _matrix is Av1Constants.McSmpteYcgco ? 2 * Math.Abs(_cC) : Math.Max(Math.Max(Math.Abs(_cRV), Math.Abs(_cBU)), Math.Abs(_cGU) + Math.Abs(_cGV));
        return (Math.Abs(_cY) * lumaMagnitude) + (chroma * chromaMagnitude) <= Limit ? VectorKind.Matrix : VectorKind.None;
    }

    // The Rgba64 pixels of a matrix: the coefficients k are split in 256 * high + low (ConvertRowVectorWide), where low is
    // 0 to 255 and the magnitude of high is at most ( |k| >> 8 ) + 1. The coefficients, the sum of the products of the high
    // parts, the sum of the products of the low parts and the rounding, and the final sum must fit in 32 bits
    private VectorKind GetWideVectorKind(long lumaMagnitude, long chromaMagnitude)
    {
        if (_monochrome || _layout is not PixelFormat.Rgba64 || _matrix is Av1Constants.McIdentity or Av1Constants.McSmpte2085)
            return VectorKind.None;

        var (cY, cRV, cGU, cGV, cBU, cC) = (Math.Abs(_cY), Math.Abs(_cRV), Math.Abs(_cGU), Math.Abs(_cGV), Math.Abs(_cBU), Math.Abs(_cC));
        if (Math.Max(Math.Max(cY, cC), Math.Max(Math.Max(cRV, cBU), Math.Max(cGU, cGV))) > int.MaxValue)
            return VectorKind.None;

        // Each component adds at most two chroma products to the luma
        var chromaHigh = _matrix is Av1Constants.McSmpteYcgco ? 2 * ((cC >> 8) + 1) : Math.Max(Math.Max((cRV >> 8) + 1, (cBU >> 8) + 1), (cGU >> 8) + 1 + (cGV >> 8) + 1);
        var high = ((cY >> 8) * lumaMagnitude) + (chromaHigh * chromaMagnitude);
        var low = (255 * (lumaMagnitude + (2 * chromaMagnitude))) + Half;
        return low <= int.MaxValue && high + (low >> 8) + 1 <= int.MaxValue ? VectorKind.WideMatrix : VectorKind.None;
    }

    // The operations of ConvertAlpha and ConvertWideAlpha fit in 32 bits. In full range, the sum t = s * r + alphaMax / 2 and
    // t + ( t >> n ) + 1. In limited range, the product of the coefficient for 8-bit pixels, and for Rgba64 pixels the split
    // of the coefficient of GetWideVectorKind
    private bool CanConvertAlphaVector()
    {
        if (_alphaFullRange)
        {
            var sum = ((long)_alphaMax * _alphaRemainder) + (_alphaMax / 2);
            return sum + (sum >> _alphaBitDepth) + 1 <= int.MaxValue;
        }

        long magnitude = Math.Max(_alphaOffset, _alphaMax - _alphaOffset);
        if (_outputMax is 255)
            return (_cAlpha * magnitude) + Half <= int.MaxValue;

        var low = (255 * magnitude) + Half;
        return _cAlpha <= int.MaxValue && low <= int.MaxValue && ((_cAlpha >> 8) * magnitude) + (low >> 8) + 1 <= int.MaxValue;
    }

    /// <summary>Verifies that samples that use the matrix coefficients can be converted.</summary>
    /// <param name="binding">The format of the file, which errors report.</param>
    /// <param name="matrixCoefficients">The matrix coefficients code point.</param>
    /// <param name="isMonochrome">Whether the image has no chroma: the matrix does not apply to it.</param>
    /// <param name="subsamplingX">The horizontal subsampling of the chroma planes.</param>
    /// <param name="subsamplingY">The vertical subsampling of the chroma planes.</param>
    /// <param name="colorPrimaries">The color primaries code point that applies to the image.</param>
    /// <param name="transferCharacteristics">The transfer characteristics code point that applies to the image.</param>
    /// <exception cref="UnsupportedImageFeatureException">
    /// The matrix coefficients are not supported, they are derived from color primaries that have no chromaticities, or
    /// they need transfer characteristics that the image does not declare.
    /// </exception>
    /// <exception cref="InvalidImageContentException">The identity matrix is used with subsampled chroma.</exception>
    public static void EnsureSupported(HeifCodecBinding binding, int matrixCoefficients, bool isMonochrome, int subsamplingX, int subsamplingY, int colorPrimaries = Av1Constants.CpUnspecified, int transferCharacteristics = Av1Constants.TcUnspecified)
    {
        if (isMonochrome)
            return;

        if (matrixCoefficients is not (Av1Constants.McIdentity or Av1Constants.McBt709 or Av1Constants.McUnspecified or Av1Constants.McFcc or Av1Constants.McBt470BG
            or Av1Constants.McBt601 or Av1Constants.McSmpte240 or Av1Constants.McSmpteYcgco or Av1Constants.McBt2020Ncl or Av1Constants.McBt2020Cl or Av1Constants.McSmpte2085
            or Av1Constants.McChromatNcl or Av1Constants.McChromatCl or Av1Constants.McIctcp))
        {
            throw binding.Unsupported($"The matrix coefficients {matrixCoefficients} of the {binding.Name} image are not supported.", "matrix coefficients");
        }

        if (matrixCoefficients is Av1Constants.McBt2020Cl or Av1Constants.McSmpte2085 or Av1Constants.McChromatNcl or Av1Constants.McChromatCl or Av1Constants.McIctcp && !binding.Supports(HeifContainerFeatures.ExtendedMatrices))
            throw binding.Unsupported($"The matrix coefficients {matrixCoefficients} of the {binding.Name} image are not supported.", "matrix coefficients");

        // The chromaticity-derived coefficients are the ones of the color primaries: unspecified or reserved primaries give none
        if (matrixCoefficients is Av1Constants.McChromatNcl or Av1Constants.McChromatCl && (colorPrimaries is < 0 or > byte.MaxValue || !CicpPrimaries.IsSupported((byte)colorPrimaries)))
            throw binding.Unsupported($"The matrix coefficients of the {binding.Name} image are derived from its color primaries ({colorPrimaries}), which have no chromaticities.", "matrix coefficients");

        // The constant luminance coefficients apply the transfer characteristics function to the luminance, and ICtCp is
        // defined for PQ and for HLG: unspecified or reserved transfer characteristics give no conversion
        var hasTransfer = transferCharacteristics is >= 0 and <= byte.MaxValue && CicpTransfer.IsSupported((byte)transferCharacteristics);
        if (matrixCoefficients is Av1Constants.McBt2020Cl or Av1Constants.McChromatCl && !hasTransfer)
            throw binding.Unsupported($"The constant luminance matrix coefficients of the {binding.Name} image need its transfer characteristics ({transferCharacteristics}), which have no function.", "matrix coefficients");

        if (matrixCoefficients is Av1Constants.McIctcp && transferCharacteristics is not (CicpTransfer.Pq or CicpTransfer.Hlg))
            throw binding.Unsupported($"The ICtCp matrix coefficients of the {binding.Name} image are defined for the PQ and HLG transfer characteristics, not for {transferCharacteristics}.", "matrix coefficients");

        if (matrixCoefficients is Av1Constants.McIdentity && (subsamplingX is not 0 || subsamplingY is not 0))
            throw binding.Invalid("the identity matrix requires 4:4:4 samples.");
    }

    private static long RoundedDivide(Int128 numerator, Int128 denominator) => (long)(((2 * numerator) + denominator) / (2 * denominator));

    private static long RoundedDivide(BigInteger numerator, BigInteger denominator) => (long)(((2 * numerator) + denominator) / (2 * denominator));

    // ITU-T H.273, section 8.3, MatrixCoefficients 12: KR and KB from the chromaticities (x, y) of the primaries and of the
    // white point, with z = 1 - x - y. Both are fractions of one denominator; the chromaticities are integers over a
    // common denominator, which the two equations cancel
    private static (BigInteger Kr, BigInteger Kb, BigInteger Denominator) GetChromaticityDerivedWeights(HeifCodecBinding binding, int colorPrimaries)
    {
        Span<int> values = stackalloc int[8];
        if (colorPrimaries is < 0 or > byte.MaxValue || !CicpPrimaries.TryGetChromaticities((byte)colorPrimaries, values))
            throw binding.Unsupported($"The matrix coefficients of the {binding.Name} image are derived from its color primaries ({colorPrimaries}), which have no chromaticities.", "matrix coefficients");

        BigInteger one = CicpPrimaries.GetDenominator((byte)colorPrimaries);
        BigInteger xR = values[0], yR = values[1], xG = values[2], yG = values[3], xB = values[4], yB = values[5], xW = values[6], yW = values[7];
        var (zR, zG, zB, zW) = (one - xR - yR, one - xG - yG, one - xB - yB, one - xW - yW);
        var denominator = yW * ((xR * ((yG * zB) - (yB * zG))) + (xG * ((yB * zR) - (yR * zB))) + (xB * ((yR * zG) - (yG * zR))));
        var kr = yR * ((xW * ((yG * zB) - (yB * zG))) + (yW * ((xB * zG) - (xG * zB))) + (zW * ((xG * yB) - (xB * yG))));
        var kb = yB * ((xW * ((yR * zG) - (yG * zR))) + (yW * ((xG * zR) - (xR * zG))) + (zW * ((xR * yG) - (xG * yR))));
        return denominator.Sign < 0 ? (-kr, -kb, -denominator) : (kr, kb, denominator);
    }

    /// <summary>Gets the number of bytes of a pixel of the layout.</summary>
    public int BytesPerPixel => PixelFormats.GetBytesPerPixel(_layout);

    /// <summary>Gets whether <see cref="ConvertRow"/> has a vector path for the rows of the image, where the hardware accelerates it.</summary>
    internal bool HasVectorPath => _vectorKind is not VectorKind.None;

    /// <summary>
    /// Gets whether the chroma planes are not subsampled: <see cref="UpsampleChromaRow"/> copies the chroma row of the luma row,
    /// which the conversion can read in place.
    /// </summary>
    public bool HasFullResolutionChroma => _subX is 0;

    /// <summary>
    /// Produces the chroma samples of a luma row at the resolution of the luma plane.
    /// </summary>
    /// <param name="image">The planes.</param>
    /// <param name="plane">The chroma plane: 1 or 2.</param>
    /// <param name="y">The luma row.</param>
    /// <param name="width">The width of the image: the chroma samples beyond it are not read.</param>
    /// <param name="height">The height of the image.</param>
    /// <param name="destination">The upsampled row: the width of the image.</param>
    public void UpsampleChromaRow(HeifPlanarImage image, int plane, int y, int width, int height, Span<ushort> destination)
    {
        if (_subX is 0)
        {
            image.GetRow(plane, y)[..width].CopyTo(destination);
            return;
        }

        // The chroma row nearest to the luma row, and the other row that the filter reads: the one below for co-located
        // samples, otherwise the one on the other side of the luma row; the row itself without vertical subsampling
        var chromaHeight = (height + _subY) >> _subY;
        var nearIndex = y >> _subY;
        int otherIndex;
        if (_subY is 0)
        {
            otherIndex = y;
        }
        else if (_chromaSamplePosition is Av1Constants.CspColocated)
        {
            otherIndex = Math.Min(nearIndex + 1, chromaHeight - 1);
        }
        else
        {
            otherIndex = Math.Clamp((y & 1) is 0 ? nearIndex - 1 : nearIndex + 1, 0, chromaHeight - 1);
        }

        UpsampleRow(image.GetRow(plane, nearIndex), image.GetRow(plane, otherIndex), y & 1, destination[..width]);
    }

    /// <summary>
    /// Produces the chroma samples of a luma row from the chroma rows that the filter reads: the vector path of
    /// <see cref="UpsampleRowScalar"/>, which it equals, for samples of at most 12 bits that are not co-located.
    /// </summary>
    /// <param name="near">The chroma row nearest to the luma row.</param>
    /// <param name="other">The other chroma row: the row below for co-located samples, otherwise the row on the other side of the luma row; <paramref name="near"/> without vertical subsampling.</param>
    /// <param name="parity">The parity of the luma row.</param>
    /// <param name="destination">The upsampled row: the width of the image.</param>
    internal void UpsampleRow(ReadOnlySpan<ushort> near, ReadOnlySpan<ushort> other, int parity, Span<ushort> destination)
    {
        var width = destination.Length;
        if (!Vector128.IsHardwareAccelerated || _max > 4095 || (_subY is 1 && _chromaSamplePosition is Av1Constants.CspColocated))
        {
            UpsampleRowScalar(near, other, parity, destination, 0, width);
            return;
        }

        // Without vertical subsampling the row is blended with itself, 3 * c + c = 4 * c, and the formulas of 4:2:2 are the
        // ones below with both sides multiplied by 4. The blends of 8 chroma samples i give the luma samples 2 * i and
        // 2 * i + 1, from the blends of the samples i - 1, i and i + 1: the first chroma sample and the last ones, whose
        // neighbours are replicated, are left to the scalar path. The sums of blends of samples of at most 12 bits fit in
        // 16 bits: 3 * 16380 + 16380 + 8 is 65528
        var chromaWidth = (width + 1) >> 1;
        var cosited = _subY is 0 ? _chromaSamplePosition is not Av1Constants.CspUnknown : _chromaSamplePosition is Av1Constants.CspVertical;
        var round2 = Vector128.Create((ushort)2);
        var round4 = Vector128.Create((ushort)4);
        var round8 = Vector128.Create((ushort)8);

        // The slices hold the samples of the loop: i + 8 is at most chromaWidth - 1 and 2 * i + 15 at most width - 1
        ref var nearRow = ref unsafe(MemoryMarshal.GetReference(near[..chromaWidth]));
        ref var otherRow = ref unsafe(MemoryMarshal.GetReference(other[..chromaWidth]));
        ref var output = ref unsafe(MemoryMarshal.GetReference(destination));
        var i = 1;
        for (; i + 9 <= chromaWidth && 2 * (i + 8) <= width; i += 8)
        {
            var current = Blend(ref nearRow, ref otherRow, i);
            var next = Blend(ref nearRow, ref otherRow, i + 1);
            Vector128<ushort> even;
            Vector128<ushort> odd;
            if (cosited)
            {
                even = (current + round2) >>> 2;
                odd = (current + next + round4) >>> 3;
            }
            else
            {
                var previous = Blend(ref nearRow, ref otherRow, i - 1);
                var center = current * 3;
                even = (center + previous + round8) >>> 4;
                odd = (center + next + round8) >>> 4;
            }

            Vector128<ushort> first;
            Vector128<ushort> second;
            if (AdvSimd.Arm64.IsSupported)
            {
                first = AdvSimd.Arm64.ZipLow(even, odd);
                second = AdvSimd.Arm64.ZipHigh(even, odd);
            }
            else
            {
                // Interleaved: the even sample in the low half of each 32-bit lane
                var (evenLow, evenHigh) = Vector128.Widen(even);
                var (oddLow, oddHigh) = Vector128.Widen(odd);
                first = (evenLow | (oddLow << 16)).AsUInt16();
                second = (evenHigh | (oddHigh << 16)).AsUInt16();
            }

            unsafe
            {
                first.StoreUnsafe(ref Unsafe.Add(ref output, 2 * i));
                second.StoreUnsafe(ref Unsafe.Add(ref output, (2 * i) + 8));
            }
        }

        UpsampleRowScalar(near, other, parity, destination, 0, Math.Min(2, width));
        UpsampleRowScalar(near, other, parity, destination, Math.Max(2 * i, 2), width);

        // 3 * near + other for 8 chroma samples
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static Vector128<ushort> Blend(ref ushort near, ref ushort other, int index)
            => (unsafe(Vector128.LoadUnsafe(ref Unsafe.Add(ref near, index))) * 3) + unsafe(Vector128.LoadUnsafe(ref Unsafe.Add(ref other, index)));
    }

    /// <summary>The upsampling of <see cref="UpsampleRow"/>, one sample at a time: the reference of the vector path.</summary>
    /// <param name="near">The chroma row nearest to the luma row.</param>
    /// <param name="other">The other chroma row.</param>
    /// <param name="parity">The parity of the luma row.</param>
    /// <param name="destination">The upsampled row: the width of the image.</param>
    /// <param name="start">The first luma sample to produce.</param>
    /// <param name="end">The luma sample after the last one to produce.</param>
    internal void UpsampleRowScalar(ReadOnlySpan<ushort> near, ReadOnlySpan<ushort> other, int parity, Span<ushort> destination, int start, int end)
    {
        var chromaWidth = (destination.Length + _subX) >> _subX;
        if (_subY is 0)
        {
            var row = near;
            if (_chromaSamplePosition is not Av1Constants.CspUnknown)
            {
                // 4:2:2 with chroma samples at the position of the luma samples of even columns (HEVC): a luma sample
                // between two of them takes their mean
                for (var x = start; x < end; x++)
                {
                    var i = x >> 1;
                    destination[x] = (x & 1) is 0 ? row[i] : (ushort)((row[i] + row[Math.Min(i + 1, chromaWidth - 1)] + 1) >> 1);
                }

                return;
            }

            // 4:2:2: the chroma samples are centered between two luma samples
            for (var x = start; x < end; x++)
            {
                var i = x >> 1;
                var neighbour = (x & 1) is 0 ? Math.Max(i - 1, 0) : Math.Min(i + 1, chromaWidth - 1);
                destination[x] = (ushort)(((3 * row[i]) + row[neighbour] + 2) >> 2);
            }

            return;
        }

        if (_chromaSamplePosition is Av1Constants.CspColocated)
        {
            var below = other;
            for (var x = start; x < end; x++)
            {
                var i = x >> 1;
                var next = Math.Min(i + 1, chromaWidth - 1);
                if (parity is 0)
                {
                    destination[x] = (x & 1) is 0 ? near[i] : (ushort)((near[i] + near[next] + 1) >> 1);
                }
                else
                {
                    destination[x] = (x & 1) is 0 ? (ushort)((near[i] + below[i] + 1) >> 1) : (ushort)((near[i] + near[next] + below[i] + below[next] + 2) >> 2);
                }
            }

            return;
        }

        var far = other;
        var vertical = _chromaSamplePosition is Av1Constants.CspVertical;
        for (var x = start; x < end; x++)
        {
            var i = x >> 1;
            var current = (3 * near[i]) + far[i];
            if (vertical)
            {
                if ((x & 1) is 0)
                {
                    destination[x] = (ushort)((current + 2) >> 2);
                }
                else
                {
                    var next = Math.Min(i + 1, chromaWidth - 1);
                    destination[x] = (ushort)((current + (3 * near[next]) + far[next] + 4) >> 3);
                }
            }
            else
            {
                var neighbour = (x & 1) is 0 ? Math.Max(i - 1, 0) : Math.Min(i + 1, chromaWidth - 1);
                destination[x] = (ushort)(((3 * current) + (3 * near[neighbour]) + far[neighbour] + 8) >> 4);
            }
        }
    }

    /// <summary>Converts the samples of a row to pixels of the layout.</summary>
    /// <param name="y">The luma samples.</param>
    /// <param name="u">The U samples at the resolution of the luma row; ignored for a monochrome image.</param>
    /// <param name="v">The V samples at the resolution of the luma row.</param>
    /// <param name="alpha">The alpha samples, or an empty span for an opaque image.</param>
    /// <param name="destination">The pixels: one per luma sample.</param>
    public void ConvertRow(ReadOnlySpan<ushort> y, ReadOnlySpan<ushort> u, ReadOnlySpan<ushort> v, ReadOnlySpan<ushort> alpha, Span<byte> destination)
    {
        var start = 0;
        if (_vectorKind is not VectorKind.None && Vector128.IsHardwareAccelerated)
        {
            start = _vectorKind switch
            {
                VectorKind.WideMatrix when alpha.IsEmpty => ConvertRowVectorWide(y, u, v, destination),
                VectorKind.WideMatrix => ConvertRowVectorWideAlpha(y, u, v, alpha, destination),
                VectorKind.Matrix when _layout is PixelFormat.Rgba32 => ConvertRowVectorRgba32(y, u, v, alpha, destination),
                VectorKind.Matrix when _layout is PixelFormat.Rgb24 => ConvertRowVectorRgb24(y, u, v, destination),
                _ => ConvertRowVector(y, u, v, alpha, destination),
            };
        }

        ConvertRowScalar(y, u, v, alpha, destination, start);
    }

    // The conversion of 8 pixels at a time, with the 32-bit integer operations of the scalar path (GetVectorKind). Returns the
    // number of pixels converted: the scalar path converts the others
    private int ConvertRowVector(ReadOnlySpan<ushort> y, ReadOnlySpan<ushort> u, ReadOnlySpan<ushort> v, ReadOnlySpan<ushort> alpha, Span<byte> destination)
    {
        var width = y.Length;
        var hasAlpha = !alpha.IsEmpty;
        var x = 0;

        // The Rgb24 pixels of 4 pixels are written as 16 bytes: the last 4 are overwritten by the pixels that follow
        var end = _layout is PixelFormat.Rgb24 ? width - 10 : width - 8;
        for (; x <= end; x += 8)
        {
            var (yLow, yHigh) = Vector128.Widen(Vector128.Create(y[x..]));
            Vector128<uint> alphaLow;
            Vector128<uint> alphaHigh;
            if (hasAlpha)
            {
                (alphaLow, alphaHigh) = Vector128.Widen(Vector128.Create(alpha[x..]));
                alphaLow = ConvertAlpha(alphaLow);
                alphaHigh = ConvertAlpha(alphaHigh);
            }
            else
            {
                alphaLow = alphaHigh = Vector128.Create(255u);
            }

            if (_vectorKind is VectorKind.Monochrome)
            {
                var grayLow = ConvertGray(yLow);
                var grayHigh = ConvertGray(yHigh);
                if (_layout is PixelFormat.Gray8)
                {
                    Vector128.Narrow(Vector128.Narrow(grayLow, grayHigh), Vector128<ushort>.Zero).GetLower().CopyTo(destination[x..]);
                }
                else
                {
                    var factor = Vector128.Create(0x010101u);
                    ((grayLow * factor) | (alphaLow << 24)).AsByte().CopyTo(destination[(4 * x)..]);
                    ((grayHigh * factor) | (alphaHigh << 24)).AsByte().CopyTo(destination[((4 * x) + 16)..]);
                }

                continue;
            }

            var (uLow, uHigh) = Vector128.Widen(Vector128.Create(u[x..]));
            var (vLow, vHigh) = Vector128.Widen(Vector128.Create(v[x..]));
            Vector128<uint> low;
            Vector128<uint> high;
            if (_vectorKind is VectorKind.Identity)
            {
                // G is Y, B is U and R is V
                low = ConvertGray(vLow) | (ConvertGray(yLow) << 8) | (ConvertGray(uLow) << 16) | (alphaLow << 24);
                high = ConvertGray(vHigh) | (ConvertGray(yHigh) << 8) | (ConvertGray(uHigh) << 16) | (alphaHigh << 24);
            }
            else
            {
                low = ConvertPixels(yLow, uLow, vLow, alphaLow);
                high = ConvertPixels(yHigh, uHigh, vHigh, alphaHigh);
            }
            if (_layout is PixelFormat.Rgba32)
            {
                low.AsByte().CopyTo(destination[(4 * x)..]);
                high.AsByte().CopyTo(destination[((4 * x) + 16)..]);
            }
            else
            {
                // R, G and B of each pixel, without A
                var indices = Vector128.Create((byte)0, 1, 2, 4, 5, 6, 8, 9, 10, 12, 13, 14, 15, 15, 15, 15);
                Vector128.Shuffle(low.AsByte(), indices).CopyTo(destination[(3 * x)..]);
                Vector128.Shuffle(high.AsByte(), indices).CopyTo(destination[((3 * x) + 12)..]);
            }
        }

        return x;
    }

    // ConvertRowVector for the Rgba32 pixels of a matrix, the pixels of an AVIF decoded to Rgba32: the coefficients in locals
    // and the pixels converted 8 at a time in the lanes of Vector256 when it is accelerated (16 per loop), 4 at a time in the
    // lanes of Vector128 otherwise (8 per loop), with the operations of ConvertPixels
    private int ConvertRowVectorRgba32(ReadOnlySpan<ushort> y, ReadOnlySpan<ushort> u, ReadOnlySpan<ushort> v, ReadOnlySpan<ushort> alpha, Span<byte> destination)
    {
        if (AdvSimd.Arm64.IsSupported && CanConvertRgba32AdvSimd(alpha.IsEmpty))
            return ConvertRowRgba32AdvSimd(y, u, v, alpha, destination);

        var width = y.Length;
        var hasAlpha = !alpha.IsEmpty;
        var coefficients = new MatrixCoefficients((int)_cY, _yOffset, _cOffset, _cbR, _crR, _cbG, _crG, _cbB, _crB, _alphaFullRange, (int)_cAlpha, _alphaOffset);
        var x = 0;
        if (Vector256.IsHardwareAccelerated)
        {
            for (; x <= width - 16; x += 16)
            {
                var (yLow, yHigh) = Vector256.Widen(Vector256.Create(y[x..]));
                var (uLow, uHigh) = Vector256.Widen(Vector256.Create(u[x..]));
                var (vLow, vHigh) = Vector256.Widen(Vector256.Create(v[x..]));
                Vector256<uint> alphaLow;
                Vector256<uint> alphaHigh;
                if (hasAlpha)
                {
                    (alphaLow, alphaHigh) = Vector256.Widen(Vector256.Create(alpha[x..]));
                    alphaLow = coefficients.ConvertAlpha(alphaLow);
                    alphaHigh = coefficients.ConvertAlpha(alphaHigh);
                }
                else
                {
                    alphaLow = alphaHigh = Vector256.Create(255u);
                }

                coefficients.Convert(yLow, uLow, vLow, alphaLow).AsByte().CopyTo(destination[(4 * x)..]);
                coefficients.Convert(yHigh, uHigh, vHigh, alphaHigh).AsByte().CopyTo(destination[((4 * x) + 32)..]);
            }
        }

        for (; x <= width - 8; x += 8)
        {
            var (yLow, yHigh) = Vector128.Widen(Vector128.Create(y[x..]));
            var (uLow, uHigh) = Vector128.Widen(Vector128.Create(u[x..]));
            var (vLow, vHigh) = Vector128.Widen(Vector128.Create(v[x..]));
            Vector128<uint> alphaLow;
            Vector128<uint> alphaHigh;
            if (hasAlpha)
            {
                (alphaLow, alphaHigh) = Vector128.Widen(Vector128.Create(alpha[x..]));
                alphaLow = coefficients.ConvertAlpha(alphaLow);
                alphaHigh = coefficients.ConvertAlpha(alphaHigh);
            }
            else
            {
                alphaLow = alphaHigh = Vector128.Create(255u);
            }

            coefficients.Convert(yLow, uLow, vLow, alphaLow).AsByte().CopyTo(destination[(4 * x)..]);
            coefficients.Convert(yHigh, uHigh, vHigh, alphaHigh).AsByte().CopyTo(destination[((4 * x) + 16)..]);
        }

        return x;
    }

    // Whether ConvertRowRgba32AdvSimd and ConvertRowRgb24AdvSimd apply: 8-bit samples, an alpha plane copied (full range),
    // and coefficients whose parts of 65536 (High16) keep the sums of their products with the samples within 16 bits
    private bool CanConvertRgba32AdvSimd(bool opaque)
    {
        if (_max is not 255 || (!opaque && !_alphaFullRange))
            return false;

        foreach (var coefficient in (ReadOnlySpan<int>)[(int)_cY, _cbR, _crR, _cbG, _crG, _cbB, _crB])
        {
            if (Math.Abs(High16(coefficient)) > 32)
                return false;
        }

        return true;
    }

    // The part of 65536 of a coefficient: coefficient = 65536 * High16( coefficient ) + (short)coefficient
    private static short High16(int coefficient) => (short)((coefficient - (short)coefficient) >> 16);

    // ConvertRowVectorRgba32 with AdvSimd, 8 pixels per loop in 16-bit lanes. Each coefficient k is 65536 * h + l, l the
    // signed 16 low bits of k: the sum of the scalar path, ( Half + sum of k * s ) >> 16 for the centered samples s, is
    // H + ( ( Half + sum of l * s ) >> 16 ) where H is the sum of h * s (CanConvertRgba32AdvSimd keeps it within 16 bits).
    // The sums of the low parts are widening multiply-accumulates (below 2^25 for samples of 8 bits), shifted and narrowed
    // to 16 bits, and the clip of each channel to 0 to 255 is a saturating narrowing; the 4 channels are interleaved into
    // pixels. Returns the number of pixels converted: the scalar path converts the others
    private int ConvertRowRgba32AdvSimd(ReadOnlySpan<ushort> y, ReadOnlySpan<ushort> u, ReadOnlySpan<ushort> v, ReadOnlySpan<ushort> alpha, Span<byte> destination)
    {
        // R does not depend on cb nor B on cr, except for YCgCo
        return (_cbR | _crB) is 0
            ? ConvertRowRgba32AdvSimd<YCbCrMatrix>(y, u, v, alpha, destination)
            : ConvertRowRgba32AdvSimd<GeneralMatrix>(y, u, v, alpha, destination);
    }

    private int ConvertRowRgba32AdvSimd<TMatrix>(ReadOnlySpan<ushort> y, ReadOnlySpan<ushort> u, ReadOnlySpan<ushort> v, ReadOnlySpan<ushort> alpha, Span<byte> destination)
    {
        var width = y.Length;
        var hasAlpha = !alpha.IsEmpty;
        var low = Vector128.Create((short)_cY, (short)_cbR, (short)_crR, (short)_cbG, (short)_crG, (short)_cbB, (short)_crB, 0);
        var high = Vector128.Create(High16((int)_cY), High16(_cbR), High16(_crR), High16(_cbG), High16(_crG), High16(_cbB), High16(_crB), 0);
        var half = Vector128.Create((int)Half);
        var yOffset = Vector128.Create((short)_yOffset);
        var cOffset = Vector128.Create((short)_cOffset);
        var opaque = Vector128.Create((byte)255);

        // The slices hold the samples and the pixels of the loop, whose pixels x to x + 7 are below width
        ref var yRow = ref unsafe(MemoryMarshal.GetReference(y));
        ref var uRow = ref unsafe(MemoryMarshal.GetReference(u[..width]));
        ref var vRow = ref unsafe(MemoryMarshal.GetReference(v[..width]));
        ref var alphaRow = ref unsafe(MemoryMarshal.GetReference(hasAlpha ? alpha[..width] : alpha));
        ref var output = ref unsafe(MemoryMarshal.GetReference(destination[..(4 * width)]));
        var x = 0;
        for (; x <= width - 8; x += 8)
        {
            var luma = unsafe(Vector128.LoadUnsafe(ref yRow, (nuint)x)).AsInt16() - yOffset;
            var cb = unsafe(Vector128.LoadUnsafe(ref uRow, (nuint)x)).AsInt16() - cOffset;
            var cr = unsafe(Vector128.LoadUnsafe(ref vRow, (nuint)x)).AsInt16() - cOffset;
            var lumaLow = AdvSimd.MultiplyBySelectedScalarWideningLowerAndAdd(half, luma.GetLower(), low, 0);
            var lumaHigh = AdvSimd.MultiplyBySelectedScalarWideningUpperAndAdd(half, luma, low, 0);
            var lumaParts = AdvSimd.MultiplyBySelectedScalar(luma, high, 0);
            Vector128<byte> r;
            Vector128<byte> b;
            if (typeof(TMatrix) == typeof(YCbCrMatrix))
            {
                r = ChannelAdvSimd(lumaLow, lumaHigh, lumaParts, cr, low, high, 2);
                b = ChannelAdvSimd(lumaLow, lumaHigh, lumaParts, cb, low, high, 5);
            }
            else
            {
                r = ChannelAdvSimd(lumaLow, lumaHigh, lumaParts, cb, cr, low, high, 1, 2);
                b = ChannelAdvSimd(lumaLow, lumaHigh, lumaParts, cb, cr, low, high, 5, 6);
            }

            var g = ChannelAdvSimd(lumaLow, lumaHigh, lumaParts, cb, cr, low, high, 3, 4);
            var a = hasAlpha ? AdvSimd.ExtractNarrowingLower(unsafe(Vector128.LoadUnsafe(ref alphaRow, (nuint)x))).ToVector128() : opaque;
            var rg = AdvSimd.Arm64.ZipLow(r, g).AsUInt16();
            var ba = AdvSimd.Arm64.ZipLow(b, a).AsUInt16();
            unsafe
            {
                AdvSimd.Arm64.ZipLow(rg, ba).AsByte().StoreUnsafe(ref output, 4 * (nuint)x);
                AdvSimd.Arm64.ZipHigh(rg, ba).AsByte().StoreUnsafe(ref output, (4 * (nuint)x) + 16);
            }
        }

        return x;
    }

    // ConvertRowRgba32AdvSimd for the Rgb24 pixels of an opaque image: the 24 bytes of the 8 pixels of a loop are gathered
    // from their R, G and B channels by two table lookups. Returns the number of pixels converted: the scalar path converts
    // the others
    private int ConvertRowRgb24AdvSimd(ReadOnlySpan<ushort> y, ReadOnlySpan<ushort> u, ReadOnlySpan<ushort> v, Span<byte> destination)
    {
        var width = y.Length;
        var low = Vector128.Create((short)_cY, (short)_cbR, (short)_crR, (short)_cbG, (short)_crG, (short)_cbB, (short)_crB, 0);
        var high = Vector128.Create(High16((int)_cY), High16(_cbR), High16(_crR), High16(_cbG), High16(_crG), High16(_cbB), High16(_crB), 0);
        var half = Vector128.Create((int)Half);
        var yOffset = Vector128.Create((short)_yOffset);
        var cOffset = Vector128.Create((short)_cOffset);

        // The table holds R in the bytes 0 to 7, G in the bytes 8 to 15 and B in the bytes 16 to 23
        var first = Vector128.Create((byte)0, 8, 16, 1, 9, 17, 2, 10, 18, 3, 11, 19, 4, 12, 20, 5);
        var second = Vector128.Create((byte)13, 21, 6, 14, 22, 7, 15, 23, 0, 0, 0, 0, 0, 0, 0, 0);
        var x = 0;
        for (; x <= width - 8; x += 8)
        {
            var luma = Vector128.Create(y[x..]).AsInt16() - yOffset;
            var cb = Vector128.Create(u[x..]).AsInt16() - cOffset;
            var cr = Vector128.Create(v[x..]).AsInt16() - cOffset;
            var lumaLow = AdvSimd.MultiplyBySelectedScalarWideningLowerAndAdd(half, luma.GetLower(), low, 0);
            var lumaHigh = AdvSimd.MultiplyBySelectedScalarWideningUpperAndAdd(half, luma, low, 0);
            var lumaParts = AdvSimd.MultiplyBySelectedScalar(luma, high, 0);
            var r = ChannelAdvSimd(lumaLow, lumaHigh, lumaParts, cb, cr, low, high, 1, 2);
            var g = ChannelAdvSimd(lumaLow, lumaHigh, lumaParts, cb, cr, low, high, 3, 4);
            var b = ChannelAdvSimd(lumaLow, lumaHigh, lumaParts, cb, cr, low, high, 5, 6);
            var table = (Vector128.Create(r.GetLower(), g.GetLower()), b);
            AdvSimd.Arm64.VectorTableLookup(table, first).CopyTo(destination[(3 * x)..]);
            AdvSimd.Arm64.VectorTableLookup(table, second).GetLower().CopyTo(destination[((3 * x) + 16)..]);
        }

        return x;
    }

    // A channel of 8 pixels of ConvertRowRgba32AdvSimd in the 8 lower bytes, from the coefficients of the cb and cr samples at
    // their indexes
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> ChannelAdvSimd(Vector128<int> lumaLow, Vector128<int> lumaHigh, Vector128<short> lumaParts, Vector128<short> cb, Vector128<short> cr, Vector128<short> low, Vector128<short> high, [ConstantExpected(Max = (byte)7)] byte cbIndex, [ConstantExpected(Max = (byte)7)] byte crIndex)
    {
        var sumLow = AdvSimd.MultiplyBySelectedScalarWideningLowerAndAdd(AdvSimd.MultiplyBySelectedScalarWideningLowerAndAdd(lumaLow, cb.GetLower(), low, cbIndex), cr.GetLower(), low, crIndex);
        var sumHigh = AdvSimd.MultiplyBySelectedScalarWideningUpperAndAdd(AdvSimd.MultiplyBySelectedScalarWideningUpperAndAdd(lumaHigh, cb, low, cbIndex), cr, low, crIndex);
        var parts = AdvSimd.MultiplyAddBySelectedScalar(AdvSimd.MultiplyAddBySelectedScalar(lumaParts, cb, high, cbIndex), cr, high, crIndex);
        var shifted = AdvSimd.ShiftRightLogicalNarrowingUpper(AdvSimd.ShiftRightLogicalNarrowingLower(sumLow, 16), sumHigh, 16);
        return AdvSimd.ExtractNarrowingSaturateUnsignedLower(shifted + parts).ToVector128();
    }

    // ChannelAdvSimd for a channel that depends on one of the chroma samples
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> ChannelAdvSimd(Vector128<int> lumaLow, Vector128<int> lumaHigh, Vector128<short> lumaParts, Vector128<short> chroma, Vector128<short> low, Vector128<short> high, [ConstantExpected(Max = (byte)7)] byte index)
    {
        var sumLow = AdvSimd.MultiplyBySelectedScalarWideningLowerAndAdd(lumaLow, chroma.GetLower(), low, index);
        var sumHigh = AdvSimd.MultiplyBySelectedScalarWideningUpperAndAdd(lumaHigh, chroma, low, index);
        var parts = AdvSimd.MultiplyAddBySelectedScalar(lumaParts, chroma, high, index);
        var shifted = AdvSimd.ShiftRightLogicalNarrowingUpper(AdvSimd.ShiftRightLogicalNarrowingLower(sumLow, 16), sumHigh, 16);
        return AdvSimd.ExtractNarrowingSaturateUnsignedLower(shifted + parts).ToVector128();
    }

    // ConvertRowVector for the Rgb24 pixels of a matrix, the pixels of an opaque AVIF: the coefficients in locals, and with AVX2
    // the pixels converted 8 at a time in the lanes of Vector256 (16 per loop), whose halves drop the A of their 4 pixels.
    // The 12 bytes of 4 pixels are written as 16 bytes: the last 4 are overwritten by the pixels that follow
    private int ConvertRowVectorRgb24(ReadOnlySpan<ushort> y, ReadOnlySpan<ushort> u, ReadOnlySpan<ushort> v, Span<byte> destination)
    {
        if (AdvSimd.Arm64.IsSupported && CanConvertRgba32AdvSimd(opaque: true))
            return ConvertRowRgb24AdvSimd(y, u, v, destination);

        var width = y.Length;
        var coefficients = new MatrixCoefficients((int)_cY, _yOffset, _cOffset, _cbR, _crR, _cbG, _crG, _cbB, _crB, _alphaFullRange, (int)_cAlpha, _alphaOffset);
        var indices = Vector128.Create((byte)0, 1, 2, 4, 5, 6, 8, 9, 10, 12, 13, 14, 15, 15, 15, 15);
        var x = 0;
        if (Avx2.IsSupported)
        {
            var indices256 = Vector256.Create(indices, indices);
            var opaque = Vector256.Create(255u);
            for (; x <= width - 18; x += 16)
            {
                var (yLow, yHigh) = Vector256.Widen(Vector256.Create(y[x..]));
                var (uLow, uHigh) = Vector256.Widen(Vector256.Create(u[x..]));
                var (vLow, vHigh) = Vector256.Widen(Vector256.Create(v[x..]));
                var low = Avx2.Shuffle(coefficients.Convert(yLow, uLow, vLow, opaque).AsByte(), indices256);
                var high = Avx2.Shuffle(coefficients.Convert(yHigh, uHigh, vHigh, opaque).AsByte(), indices256);
                low.GetLower().CopyTo(destination[(3 * x)..]);
                low.GetUpper().CopyTo(destination[((3 * x) + 12)..]);
                high.GetLower().CopyTo(destination[((3 * x) + 24)..]);
                high.GetUpper().CopyTo(destination[((3 * x) + 36)..]);
            }
        }

        var alpha = Vector128.Create(255u);
        for (; x <= width - 10; x += 8)
        {
            var (yLow, yHigh) = Vector128.Widen(Vector128.Create(y[x..]));
            var (uLow, uHigh) = Vector128.Widen(Vector128.Create(u[x..]));
            var (vLow, vHigh) = Vector128.Widen(Vector128.Create(v[x..]));
            Vector128.Shuffle(coefficients.Convert(yLow, uLow, vLow, alpha).AsByte(), indices).CopyTo(destination[(3 * x)..]);
            Vector128.Shuffle(coefficients.Convert(yHigh, uHigh, vHigh, alpha).AsByte(), indices).CopyTo(destination[((3 * x) + 12)..]);
        }

        return x;
    }

    // Four pixels of 8-bit R, G, B and A in the bytes of their 32-bit lanes
    private Vector128<uint> ConvertPixels(Vector128<uint> y, Vector128<uint> u, Vector128<uint> v, Vector128<uint> alpha)
    {
        var luma = (Vector128.Create((int)_cY) * (y.AsInt32() - Vector128.Create(_yOffset))) + Vector128.Create((int)Half);
        var cb = u.AsInt32() - Vector128.Create(_cOffset);
        var cr = v.AsInt32() - Vector128.Create(_cOffset);
        var r = ClipToByte((luma + (cb * _cbR) + (cr * _crR)) >> 16);
        var g = ClipToByte((luma + (cb * _cbG) + (cr * _crG)) >> 16);
        var b = ClipToByte((luma + (cb * _cbB) + (cr * _crB)) >> 16);
        return r | (g << 8) | (b << 16) | (alpha << 24);
    }

    // The conversion of 8 pixels at a time to Rgba64 pixels without alpha. The products of the coefficients (16 fractional
    // bits) and of samples of more than 8 bits do not fit in 32 bits: each coefficient k is split in 256 * ( k >> 8 ) +
    // ( k & 255 ), and the conversion of the scalar path, ( 256 * high + low ) >> 16, is ( high + ( low >> 8 ) ) >> 8 where
    // high sums the products of the high parts, and low the products of the low parts and the rounding (GetWideVectorKind).
    // Returns the number of pixels converted: the scalar path converts the others
    private int ConvertRowVectorWide(ReadOnlySpan<ushort> y, ReadOnlySpan<ushort> u, ReadOnlySpan<ushort> v, Span<byte> destination)
    {
        var width = y.Length;
        var coefficients = new WideCoefficients((int)_cY, _yOffset, _cOffset, _cbR, _crR, _cbG, _crG, _cbB, _crB);
        var opaque = Vector128.Create(65535u);
        var x = 0;
        for (; x <= width - 8; x += 8)
        {
            var (yLow, yHigh) = Vector128.Widen(Vector128.Create(y[x..]));
            var (uLow, uHigh) = Vector128.Widen(Vector128.Create(u[x..]));
            var (vLow, vHigh) = Vector128.Widen(Vector128.Create(v[x..]));
            ConvertWidePixels(yLow, uLow, vLow, opaque, coefficients, destination[(8 * x)..]);
            ConvertWidePixels(yHigh, uHigh, vHigh, opaque, coefficients, destination[((8 * x) + 32)..]);
        }

        return x;
    }

    // ConvertRowVectorWide with an alpha plane (ConvertWideAlpha). A method of its own: with both loops in one method, the
    // loop of opaque rows keeps its coefficients in memory and costs about 6% more
    private int ConvertRowVectorWideAlpha(ReadOnlySpan<ushort> y, ReadOnlySpan<ushort> u, ReadOnlySpan<ushort> v, ReadOnlySpan<ushort> alpha, Span<byte> destination)
    {
        var width = y.Length;
        var coefficients = new WideCoefficients((int)_cY, _yOffset, _cOffset, _cbR, _crR, _cbG, _crG, _cbB, _crB);
        var alphaKind = _alphaFullRange ? (_alphaMax == _outputMax ? AlphaKind.Copy : AlphaKind.FullRange) : AlphaKind.LimitedRange;
        var alphaCoefficients = new AlphaCoefficients(alphaKind, _alphaQuotient, _alphaRemainder, _alphaMax / 2, _alphaBitDepth, _alphaOffset, (int)_cAlpha);
        var x = 0;
        for (; x <= width - 8; x += 8)
        {
            var (yLow, yHigh) = Vector128.Widen(Vector128.Create(y[x..]));
            var (uLow, uHigh) = Vector128.Widen(Vector128.Create(u[x..]));
            var (vLow, vHigh) = Vector128.Widen(Vector128.Create(v[x..]));
            var (alphaLow, alphaHigh) = Vector128.Widen(Vector128.Create(alpha[x..]));
            ConvertWidePixels(yLow, uLow, vLow, ConvertWideAlpha(alphaLow, alphaCoefficients), coefficients, destination[(8 * x)..]);
            ConvertWidePixels(yHigh, uHigh, vHigh, ConvertWideAlpha(alphaHigh, alphaCoefficients), coefficients, destination[((8 * x) + 32)..]);
        }

        return x;
    }

    // Four Rgba64 pixels of ConvertRowVectorWide
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ConvertWidePixels(Vector128<uint> y, Vector128<uint> u, Vector128<uint> v, Vector128<uint> alpha, in WideCoefficients coefficients, Span<byte> destination)
    {
        var luma = y.AsInt32() - Vector128.Create(coefficients.YOffset);
        var cb = u.AsInt32() - Vector128.Create(coefficients.COffset);
        var cr = v.AsInt32() - Vector128.Create(coefficients.COffset);
        var lumaHigh = luma * (coefficients.Y >> 8);
        var lumaLow = (luma * (coefficients.Y & 255)) + Vector128.Create((int)Half);
        var r = ConvertWideComponent(lumaHigh, lumaLow, cb, cr, coefficients.CbR, coefficients.CrR);
        var g = ConvertWideComponent(lumaHigh, lumaLow, cb, cr, coefficients.CbG, coefficients.CrG);
        var b = ConvertWideComponent(lumaHigh, lumaLow, cb, cr, coefficients.CbB, coefficients.CrB);

        // R and G, then B and A, in the 32-bit lanes: a pixel is the 64-bit lane of both
        var (redGreenFirst, redGreenSecond) = Vector128.Widen(r | (g << 16));
        var (blueAlphaFirst, blueAlphaSecond) = Vector128.Widen(b | (alpha << 16));
        (redGreenFirst | (blueAlphaFirst << 32)).AsByte().CopyTo(destination);
        (redGreenSecond | (blueAlphaSecond << 32)).AsByte().CopyTo(destination[16..]);
    }

    // A component of 4 pixels of ConvertRowVectorWide, clipped to 16 bits
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<uint> ConvertWideComponent(Vector128<int> lumaHigh, Vector128<int> lumaLow, Vector128<int> cb, Vector128<int> cr, int cbCoefficient, int crCoefficient)
    {
        var high = lumaHigh + (cb * (cbCoefficient >> 8)) + (cr * (crCoefficient >> 8));
        var low = lumaLow + (cb * (cbCoefficient & 255)) + (cr * (crCoefficient & 255));
        return Vector128.Min(Vector128.Max((high + (low >> 8)) >> 8, Vector128<int>.Zero), Vector128.Create(65535)).AsUInt32();
    }

    // ConvertUnmatrixed of 8-bit samples to 8-bit samples: the samples themselves in full range
    private Vector128<uint> ConvertGray(Vector128<uint> sample)
    {
        if (_fullRange)
            return sample;

        return ClipToByte(((Vector128.Create((int)_cY) * (sample.AsInt32() - Vector128.Create(_yOffset))) + Vector128.Create((int)Half)) >> 16);
    }

    // The alpha of 8-bit alpha samples: the samples themselves in full range, ( a * 255 + 127 ) / 255 being a
    private Vector128<uint> ConvertAlpha(Vector128<uint> sample)
    {
        if (_alphaFullRange)
            return sample;

        return ClipToByte(((Vector128.Create((int)_cAlpha) * (sample.AsInt32() - Vector128.Create(_alphaOffset))) + Vector128.Create((int)Half)) >> 16);
    }

    // The 16-bit alpha of ConvertRowVectorWideAlpha, with the 32-bit operations of CanConvertAlphaVector. In full range, the
    // samples themselves for a 16-bit plane, otherwise ( s * 65535 + alphaMax / 2 ) / alphaMax, which is s * q + t / alphaMax
    // with t = s * r + alphaMax / 2 (65535 = q * alphaMax + r). The maximum is 2^n - 1, and t / ( 2^n - 1 ) is
    // ( t + ( t >> n ) + 1 ) >> n for every t below 2^n * ( 2^n - 1 ): t is at most alphaMax * ( alphaMax - 1 ) + alphaMax / 2.
    // In limited range, the coefficient is split as the ones of ConvertRowVectorWide
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<uint> ConvertWideAlpha(Vector128<uint> sample, in AlphaCoefficients coefficients)
    {
        switch (coefficients.Kind)
        {
            case AlphaKind.Copy:
                return sample;

            case AlphaKind.FullRange:
                var sum = (sample * (uint)coefficients.Remainder) + Vector128.Create((uint)coefficients.Rounding);
                return (sample * (uint)coefficients.Quotient) + ((sum + (sum >>> coefficients.BitDepth) + Vector128<uint>.One) >>> coefficients.BitDepth);

            default:
                var centered = sample.AsInt32() - Vector128.Create(coefficients.Offset);
                var high = centered * (coefficients.Coefficient >> 8);
                var low = (centered * (coefficients.Coefficient & 255)) + Vector128.Create((int)Half);
                return Vector128.Min(Vector128.Max((high + (low >> 8)) >> 8, Vector128<int>.Zero), Vector128.Create(65535)).AsUInt32();
        }
    }

    private static Vector128<uint> ClipToByte(Vector128<int> value) => Vector128.Min(Vector128.Max(value, Vector128<int>.Zero), Vector128.Create(255)).AsUInt32();

    /// <summary>The conversion of <see cref="ConvertRow"/>, one pixel at a time: the reference of the vector path.</summary>
    /// <param name="y">The luma samples.</param>
    /// <param name="u">The U samples at the resolution of the luma row; ignored for a monochrome image.</param>
    /// <param name="v">The V samples at the resolution of the luma row.</param>
    /// <param name="alpha">The alpha samples, or an empty span for an opaque image.</param>
    /// <param name="destination">The pixels: one per luma sample.</param>
    /// <param name="start">The first pixel to convert.</param>
    internal void ConvertRowScalar(ReadOnlySpan<ushort> y, ReadOnlySpan<ushort> u, ReadOnlySpan<ushort> v, ReadOnlySpan<ushort> alpha, Span<byte> destination, int start = 0)
    {
        var deep = _outputMax is 65535;
        var wide = deep ? unsafe(MemoryMarshal.Cast<byte, ushort>(destination)) : default;
        for (var x = start; x < y.Length; x++)
        {
            int r;
            int g;
            int b;
            if (_monochrome)
            {
                r = g = b = ConvertUnmatrixed(y[x]);
            }
            else if (_matrix is Av1Constants.McIdentity)
            {
                g = ConvertUnmatrixed(y[x]);
                b = ConvertUnmatrixed(u[x]);
                r = ConvertUnmatrixed(v[x]);
            }
            else if (_usesTransfer)
            {
                ConvertThroughTransfer((y[x] - _yOffset) * _yScale, (u[x] - _cOffset) * _cScale, (v[x] - _cOffset) * _cScale, out r, out g, out b);
            }
            else
            {
                var luma = (_cY * (y[x] - _yOffset)) + Half;
                long cb = u[x] - _cOffset;
                long cr = v[x] - _cOffset;
                if (_matrix is Av1Constants.McSmpte2085)
                {
                    // The green is the luma; the blue and the red have a luma coefficient of their own
                    long centered = y[x] - _yOffset;
                    g = Clip(luma >> 16);
                    b = Clip(((_cYB * centered) + (_cBU * cb) + Half) >> 16);
                    r = Clip(((_cYR * centered) + (_cRV * cr) + Half) >> 16);
                }
                else if (_matrix is Av1Constants.McSmpteYcgco)
                {
                    // U is Cg and V is Co
                    g = Clip((luma + (_cC * cb)) >> 16);
                    b = Clip((luma - (_cC * cb) - (_cC * cr)) >> 16);
                    r = Clip((luma - (_cC * cb) + (_cC * cr)) >> 16);
                }
                else
                {
                    r = Clip((luma + (_cRV * cr)) >> 16);
                    g = Clip((luma - (_cGU * cb) - (_cGV * cr)) >> 16);
                    b = Clip((luma + (_cBU * cb)) >> 16);
                }
            }

            var a = _outputMax;
            if (!alpha.IsEmpty)
                a = _alphaFullRange ? (int)((((long)alpha[x] * _outputMax) + (_alphaMax / 2)) / _alphaMax) : Clip(((_cAlpha * (alpha[x] - _alphaOffset)) + Half) >> 16);

            if (_isPremultiplied && a != _outputMax)
            {
                r = Unpremultiply(r, a);
                g = Unpremultiply(g, a);
                b = Unpremultiply(b, a);
            }

            switch (_layout)
            {
                case PixelFormat.Gray8:
                    destination[x] = (byte)g;
                    break;
                case PixelFormat.Gray16:
                    wide[x] = (ushort)g;
                    break;
                case PixelFormat.Rgb24:
                    destination[3 * x] = (byte)r;
                    destination[(3 * x) + 1] = (byte)g;
                    destination[(3 * x) + 2] = (byte)b;
                    break;
                case PixelFormat.Rgba32:
                    destination[4 * x] = (byte)r;
                    destination[(4 * x) + 1] = (byte)g;
                    destination[(4 * x) + 2] = (byte)b;
                    destination[(4 * x) + 3] = (byte)a;
                    break;
                default:
                    wide[4 * x] = (ushort)r;
                    wide[(4 * x) + 1] = (ushort)g;
                    wide[(4 * x) + 2] = (ushort)b;
                    wide[(4 * x) + 3] = (ushort)a;
                    break;
            }
        }
    }

    // The constant luminance and ICtCp conversions (ITU-T H.273, section 8.3), from the normalized E'Y, E'PB and E'PR
    private void ConvertThroughTransfer(double ey, double epb, double epr, out int r, out int g, out int b)
    {
        double er;
        double eg;
        double eb;
        if (_ictcpToLms is { } ictcpToLms)
        {
            // L', M' and S' from I, CT and CP, then the linear L, M and S, then the linear R, G and B
            var lmsToRgb = _lmsToRgb!;
            var l = CicpTransfer.Decode(_transfer, (ictcpToLms[0] * ey) + (ictcpToLms[1] * epb) + (ictcpToLms[2] * epr));
            var m = CicpTransfer.Decode(_transfer, (ictcpToLms[3] * ey) + (ictcpToLms[4] * epb) + (ictcpToLms[5] * epr));
            var s = CicpTransfer.Decode(_transfer, (ictcpToLms[6] * ey) + (ictcpToLms[7] * epb) + (ictcpToLms[8] * epr));
            er = CicpTransfer.Encode(_transfer, (lmsToRgb[0] * l) + (lmsToRgb[1] * m) + (lmsToRgb[2] * s));
            eg = CicpTransfer.Encode(_transfer, (lmsToRgb[3] * l) + (lmsToRgb[4] * m) + (lmsToRgb[5] * s));
            eb = CicpTransfer.Encode(_transfer, (lmsToRgb[6] * l) + (lmsToRgb[7] * m) + (lmsToRgb[8] * s));
        }
        else
        {
            // E'B and E'R from the chroma, whose extent depends on its sign; the green from the luminance, which is linear
            eb = ey + (2 * (epb < 0 ? _nb : _pb) * epb);
            er = ey + (2 * (epr < 0 ? _nr : _pr) * epr);
            var luminance = CicpTransfer.Decode(_transfer, ey);
            var green = (luminance - (_kr * CicpTransfer.Decode(_transfer, er)) - (_kb * CicpTransfer.Decode(_transfer, eb))) / _kg;
            eg = CicpTransfer.Encode(_transfer, green);
        }

        r = ToSample(er);
        g = ToSample(eg);
        b = ToSample(eb);
    }

    // The nearest sample of the output to a normalized value, which is clipped
    private int ToSample(double value) => !(value > 0) ? 0 : value >= 1 ? _outputMax : (int)Math.Floor((value * _outputMax) + 0.5);

    private static double[] Invert(ReadOnlySpan<double> matrixOver4096)
    {
        Span<double> matrix = stackalloc double[9];
        for (var i = 0; i < 9; i++)
        {
            matrix[i] = matrixOver4096[i] / 4096;
        }

        var inverse = new double[9];
        if (!ChromaticityMath.TryInvert(matrix, inverse))
            throw new InvalidOperationException("The matrix has no inverse.");

        return inverse;
    }

    // A sample that no matrix applies to: the range is scaled to the range of the output
    private int ConvertUnmatrixed(int sample)
    {
        if (_fullRange)
            return (int)((((long)sample * _outputMax) + (_max / 2)) / _max);

        return Clip(((_cY * (sample - _yOffset)) + Half) >> 16);
    }

    // The color of a pixel from its color multiplied by its alpha: nothing is left of the color of a transparent pixel
    private int Unpremultiply(int color, int alpha)
        => alpha is 0 ? 0 : (int)Math.Min(_outputMax, (((long)color * _outputMax) + (alpha / 2)) / alpha);

    private int Clip(long value) => (int)Math.Clamp(value, 0, _outputMax);

    // The coefficients of ConvertPixels and ConvertAlpha in locals of ConvertRowVectorRgba32, with their operations on Vector128
    // and Vector256
    [StructLayout(LayoutKind.Auto)]
    private readonly struct MatrixCoefficients(int y, int yOffset, int cOffset, int cbR, int crR, int cbG, int crG, int cbB, int crB, bool alphaFullRange, int alpha, int alphaOffset)
    {
        // Four pixels of 8-bit R, G, B and A in the bytes of their 32-bit lanes
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector128<uint> Convert(Vector128<uint> ySample, Vector128<uint> uSample, Vector128<uint> vSample, Vector128<uint> alphaSample)
        {
            var luma = (Vector128.Create(y) * (ySample.AsInt32() - Vector128.Create(yOffset))) + Vector128.Create((int)Half);
            var cb = uSample.AsInt32() - Vector128.Create(cOffset);
            var cr = vSample.AsInt32() - Vector128.Create(cOffset);
            var r = ClipToByte((luma + (cb * cbR) + (cr * crR)) >> 16);
            var g = ClipToByte((luma + (cb * cbG) + (cr * crG)) >> 16);
            var b = ClipToByte((luma + (cb * cbB) + (cr * crB)) >> 16);
            return r | (g << 8) | (b << 16) | (alphaSample << 24);
        }

        // Convert on 8 pixels
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector256<uint> Convert(Vector256<uint> ySample, Vector256<uint> uSample, Vector256<uint> vSample, Vector256<uint> alphaSample)
        {
            var luma = (Vector256.Create(y) * (ySample.AsInt32() - Vector256.Create(yOffset))) + Vector256.Create((int)Half);
            var cb = uSample.AsInt32() - Vector256.Create(cOffset);
            var cr = vSample.AsInt32() - Vector256.Create(cOffset);
            var r = ClipToByte((luma + (cb * cbR) + (cr * crR)) >> 16);
            var g = ClipToByte((luma + (cb * cbG) + (cr * crG)) >> 16);
            var b = ClipToByte((luma + (cb * cbB) + (cr * crB)) >> 16);
            return r | (g << 8) | (b << 16) | (alphaSample << 24);
        }

        // ConvertAlpha
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector128<uint> ConvertAlpha(Vector128<uint> sample)
        {
            if (alphaFullRange)
                return sample;

            return ClipToByte(((Vector128.Create(alpha) * (sample.AsInt32() - Vector128.Create(alphaOffset))) + Vector128.Create((int)Half)) >> 16);
        }

        // ConvertAlpha on 8 pixels
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector256<uint> ConvertAlpha(Vector256<uint> sample)
        {
            if (alphaFullRange)
                return sample;

            return ClipToByte(((Vector256.Create(alpha) * (sample.AsInt32() - Vector256.Create(alphaOffset))) + Vector256.Create((int)Half)) >> 16);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector128<uint> ClipToByte(Vector128<int> value) => Vector128.Min(Vector128.Max(value, Vector128<int>.Zero), Vector128.Create(255)).AsUInt32();

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector256<uint> ClipToByte(Vector256<int> value) => Vector256.Min(Vector256.Max(value, Vector256<int>.Zero), Vector256.Create(255)).AsUInt32();
    }

    // The coefficients of ConvertRowVectorWide, in locals of the loop
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct WideCoefficients(int Y, int YOffset, int COffset, int CbR, int CrR, int CbG, int CrG, int CbB, int CrB);

    // The coefficients of ConvertWideAlpha, in locals of the loop
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct AlphaCoefficients(AlphaKind Kind, int Quotient, int Remainder, int Rounding, int BitDepth, int Offset, int Coefficient);

    // The matrices of ConvertRowRgba32AdvSimd: a type argument, so that the JIT drops the products that are 0
    private readonly struct YCbCrMatrix;

    private readonly struct GeneralMatrix;
}
