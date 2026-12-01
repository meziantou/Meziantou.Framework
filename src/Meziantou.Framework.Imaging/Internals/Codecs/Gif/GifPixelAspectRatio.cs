using System.Numerics;
using Meziantou.Framework.Imaging.Metadata;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The pixel aspect ratio byte of the logical screen descriptor (GIF89a specification, section 18): the width of a pixel
/// divided by its height is <c>(value + 15) / 64</c>, from 1/4 to 270/64, and 0 gives no information.
/// </summary>
internal static class GifPixelAspectRatio
{
    private const uint Denominator = 64;
    private const uint Bias = 15;

    /// <summary>Gets the ratio of a byte, in lowest terms, or <see langword="null"/> for 0.</summary>
    public static PixelAspectRatio? Decode(byte value)
    {
        if (value == 0)
            return null;

        var numerator = value + Bias;
        var divisor = 1u << Math.Min(BitOperations.TrailingZeroCount(numerator), BitOperations.TrailingZeroCount(Denominator));
        return new PixelAspectRatio(numerator / divisor, Denominator / divisor);
    }

    /// <summary>Gets the byte of a ratio, or <see langword="null"/> when no byte is exactly this ratio.</summary>
    public static byte? Encode(PixelAspectRatio ratio)
    {
        var scaled = (ulong)ratio.HorizontalSpacing * Denominator;
        if (scaled % ratio.VerticalSpacing != 0)
            return null;

        return scaled / ratio.VerticalSpacing is >= 1 + Bias and <= byte.MaxValue + Bias and var numerator ? (byte)(numerator - Bias) : null;
    }
}
