using System.Runtime.InteropServices;

namespace Meziantou.Framework.WebPlatform.Rendering;

/// <summary>
/// The conversion of the half-float pixels of a canvas (RGBA, not premultiplied, encoded with the extended transfer function
/// of sRGB in the primaries of sRGB or Display P3, 1 being the white of the standard dynamic range) to the samples of the high dynamic
/// range image files: the PQ transfer function (SMPTE ST 2084), the white being at the 203 cd/m² of Report ITU-R BT.2408
/// (https://w3c.github.io/png/#cICP-chunk), and the primaries of Rec. ITU-R BT.2020 for a sRGB canvas (they keep its
/// colors outside of sRGB), or the ones of Display P3 for a Display P3 canvas (its red is outside of BT.2020).
/// </summary>
internal static class HdrPixels
{
    /// <summary>The luminance of the white of the standard dynamic range, in cd/m².</summary>
    public const double WhiteLuminance = 203;

    /// <summary>The luminance of the largest PQ sample, in cd/m².</summary>
    public const double PqPeakLuminance = 10_000;

    /// <summary>The largest linear component a PQ sample can hold, in units of the white.</summary>
    public const double MaxLinearValue = PqPeakLuminance / WhiteLuminance;

    // The linear sRGB colors in the primaries of BT.2020 (both color spaces have the D65 white point)
    private static readonly double[] SrgbToBt2020 =
    [
        0.62740389593469903, 0.32928303837788370, 0.04331306568741723,
        0.06909728935823208, 0.91954039507545871, 0.01136231556630918,
        0.01639143887515027, 0.08801330787722575, 0.89559525324762395,
    ];

    private static readonly double[] Identity = [1, 0, 0, 0, 1, 0, 0, 0, 1];

    /// <summary>The color primaries (Rec. ITU-T H.273) of the samples of <see cref="ToPq"/>: BT.2020, or Display P3 for the pixels of this color space.</summary>
    public static byte GetColorPrimaries(RenderingColorSpace colorSpace) => colorSpace == RenderingColorSpace.DisplayP3 ? (byte)12 : (byte)9;

    /// <summary>Returns whether pixels have a color brighter than the white of the standard dynamic range.</summary>
    /// <param name="pixels">The pixels: 4 half floats per pixel, in the byte order of the platform.</param>
    public static bool HasHighlights(ReadOnlySpan<byte> pixels)
    {
        var halves = unsafe(MemoryMarshal.Cast<byte, Half>(pixels));
        for (var i = 0; i + 3 < halves.Length; i += 4)
        {
            if (halves[i + 3] > Half.Zero && (halves[i] > Half.One || halves[i + 1] > Half.One || halves[i + 2] > Half.One))
                return true;
        }

        return false;
    }

    /// <summary>Converts a component encoded with the transfer function of sRGB to linear light, from 0 to <see cref="MaxLinearValue"/>.</summary>
    public static double ToLinear(double value)
    {
        // A component outside of [0, 1] is converted by the extension of the function. A value that is not a number is 0.
        if (!(value > 0))
            return 0;

        return Math.Min(value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4), MaxLinearValue);
    }

    /// <summary>
    /// Converts pixels to PQ samples of 16 bits (RGBA, not premultiplied), in the primaries of <see cref="GetColorPrimaries"/>.
    /// The colors outside of their gamut or brighter than 10,000 cd/m² are clipped.
    /// </summary>
    /// <param name="pixels">The pixels: 4 half floats per pixel, in the byte order of the platform.</param>
    /// <param name="colorSpace">The color space of the pixels.</param>
    /// <param name="maxContentLightLevel">The luminance of the brightest component of the visible pixels (MaxCLL), in cd/m².</param>
    /// <param name="maxFrameAverageLightLevel">The average of the luminance of the brightest component of each pixel (MaxFALL), in cd/m².</param>
    public static ushort[] ToPq(ReadOnlySpan<byte> pixels, RenderingColorSpace colorSpace, out double maxContentLightLevel, out double maxFrameAverageLightLevel)
    {
        var halves = unsafe(MemoryMarshal.Cast<byte, Half>(pixels));
        var result = new ushort[halves.Length];
        var matrix = colorSpace == RenderingColorSpace.DisplayP3 ? Identity : SrgbToBt2020;
        var max = 0.0;
        var sum = 0.0;
        for (var i = 0; i + 3 < halves.Length; i += 4)
        {
            var r = ToExtendedLinear((double)halves[i]);
            var g = ToExtendedLinear((double)halves[i + 1]);
            var b = ToExtendedLinear((double)halves[i + 2]);
            var alpha = (double)halves[i + 3];
            var pixelMax = 0.0;
            for (var c = 0; c < 3; c++)
            {
                var luminance = Math.Clamp(((matrix[c * 3] * r) + (matrix[(c * 3) + 1] * g) + (matrix[(c * 3) + 2] * b)) * WhiteLuminance, 0, PqPeakLuminance);
                pixelMax = Math.Max(pixelMax, luminance);
                result[i + c] = ToUInt16(EncodePq(luminance / PqPeakLuminance));
            }

            result[i + 3] = ToUInt16(alpha);
            if (alpha > 0)
            {
                max = Math.Max(max, pixelMax);
                sum += pixelMax;
            }
        }

        maxContentLightLevel = max;
        maxFrameAverageLightLevel = halves.Length < 4 ? 0 : sum / (halves.Length / 4);
        return result;

        // The negative components are the ones of colors outside of the gamut of the canvas, which BT.2020 may have
        static double ToExtendedLinear(double value) => value < 0 ? -ToLinear(-value) : ToLinear(value);
    }

    /// <summary>The transfer function of SMPTE ST 2084 (Rec. ITU-R BT.2100, table 4), for a luminance in [0, 1] (1 is 10,000 cd/m²).</summary>
    private static double EncodePq(double luminance)
    {
        const double M1 = 2610.0 / 16384;
        const double M2 = 2523.0 / 4096 * 128;
        const double C1 = 3424.0 / 4096;
        const double C2 = 2413.0 / 4096 * 32;
        const double C3 = 2392.0 / 4096 * 32;
        var power = Math.Pow(luminance, M1);
        return Math.Pow((C1 + (C2 * power)) / (1 + (C3 * power)), M2);
    }

    private static ushort ToUInt16(double value) => value >= 1 ? ushort.MaxValue : value > 0 ? (ushort)((value * ushort.MaxValue) + 0.5) : (ushort)0;
}
