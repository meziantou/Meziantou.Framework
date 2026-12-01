using Meziantou.Framework.Imaging.Metadata;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The color description of Radiance HDR samples: linear light whose primaries and white point are the <c>PRIMARIES</c>
/// variable, or the standard primaries of Radiance without it.
/// </summary>
/// <remarks>
/// <para>
/// The label is the one a decoder gives (never applied), and the one OpenEXR chromaticities get. The pixels of a file
/// without the variable are read as those of BT.709 (sRGB) and D65, labeled <see cref="ColorTransferFunction.Linear"/>: the
/// format defines standard primaries (they share the red and the blue primaries of BT.709, and differ by 0.01 in the x of
/// green and by their white point, the equal-energy white E), but the encoders of FFmpeg and OpenImageIO write sRGB
/// primaries without the variable, and OpenImageIO, ImageMagick and Apple ImageIO read them so. Explicit
/// primaries that are those of BT.709 are labeled the same way, those that ITU-T H.273 enumerates (BT.2020, DCI-P3, Display
/// P3) are a CICP description with the linear transfer characteristics (8), and the others, the standard primaries of
/// Radiance included, an ICC profile written for them (<see cref="LinearColorProfile"/>), with linear tone curves. The
/// encoder writes the same descriptions as the variable.
/// </para>
/// <para>
/// The values of the header are decimal text: they are compared in single precision, as OpenEXR stores chromaticities
/// (so <c>0.64</c> and <c>0.6400</c> are the same value).
/// </para>
/// </remarks>
internal static class RadianceColorDescription
{
    /// <summary>Labels the metadata of a decoded image.</summary>
    /// <param name="primaries">The eight values of the <c>PRIMARIES</c> variable, or <see langword="null"/>.</param>
    /// <param name="metadata">The metadata to label.</param>
    public static void Apply(double[]? primaries, ImageMetadata metadata)
    {
        if (primaries is null)
        {
            metadata.TransferFunction = ColorTransferFunction.Linear;
            return;
        }

        var chromaticities = GetChromaticities(primaries);
        var cicp = ExrColorDescription.GetCicpPrimaries(chromaticities);
        if (cicp == 1)
        {
            metadata.TransferFunction = ColorTransferFunction.Linear;
            return;
        }

        if (cicp != 0)
        {
            metadata.Cicp = new CicpColorDescription(cicp, transferCharacteristics: 8, matrixCoefficients: 0, fullRange: true);
            return;
        }

        metadata.IccProfile = LinearColorProfile.TryCreate(chromaticities, gray: false) ?? throw new InvalidOperationException("The primaries were not validated.");
    }

    /// <summary>Determines whether eight values describe primaries and a white point an ICC profile can be written for.</summary>
    public static bool IsValid(double[] primaries) => LinearColorProfile.TryCreate(GetChromaticities(primaries), gray: false) is not null;

    /// <summary>Gets the chromaticities the encoder writes for a CICP code point of primaries (1 for an image labeled linear).</summary>
    public static ReadOnlySpan<float> GetChromaticities(byte primaries) => ExrColorDescription.GetChromaticities(primaries);

    /// <summary>Formats a chromaticity for the header: four decimals as Radiance writes it, or the shortest text that reads back as the same value.</summary>
    public static string Format(float value)
    {
        var text = value.ToString("0.0000", CultureInfo.InvariantCulture);
        return float.Parse(text, CultureInfo.InvariantCulture) == value ? text : value.ToString("R", CultureInfo.InvariantCulture);
    }

    private static float[] GetChromaticities(double[] primaries) => Array.ConvertAll(primaries, value => (float)value);
}
