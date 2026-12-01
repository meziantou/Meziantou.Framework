using Meziantou.Framework.Imaging.Metadata;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The ICC profiles of linear-light samples whose primaries and white point have no code point in ITU-T H.273: the label of
/// the pixels of the OpenEXR and Radiance HDR files that give such chromaticities.
/// </summary>
/// <remarks>
/// The colorants of a profile are rounded, and adapted to the illuminant of the connection space, so its description holds
/// the chromaticities. The encoders of these formats read them back (<see cref="TryGetChromaticities"/>), and write the
/// values of the source file.
/// </remarks>
internal static class LinearColorProfile
{
    private const string DescriptionPrefix = "Linear light, chromaticities ";
    private const uint DescriptionTag = 0x64657363; // 'desc'

    // The text of a multiLocalizedUnicodeType of one record, and the longest text the eight values give
    private const int TextOffset = 28;
    private const int MaxTextLength = 2 * 256;

    /// <summary>Creates the profile of linear-light samples.</summary>
    /// <param name="chromaticities">The x and y of red, green, blue and white.</param>
    /// <param name="gray">Whether the profile describes grayscale samples, whose color is the white point.</param>
    /// <returns>The profile, or <see langword="null"/> when the chromaticities do not define a color space or do not fit an ICC profile.</returns>
    public static IccProfile? TryCreate(ReadOnlySpan<float> chromaticities, bool gray)
    {
        Span<double> primaries = stackalloc double[6];
        for (var i = 0; i < primaries.Length; i++)
        {
            primaries[i] = chromaticities[i];
        }

        var description = new StringBuilder(DescriptionPrefix);
        for (var i = 0; i < chromaticities.Length; i++)
        {
            if (i > 0)
            {
                description.Append(' ');
            }

            description.Append(chromaticities[i].ToString("R", CultureInfo.InvariantCulture));
        }

        // The primaries of grayscale samples must define a color space too: an encoder writes them with the white point
        var profile = Create(primaries, chromaticities[6], chromaticities[7], gray: false, description.ToString());
        return gray && profile is not null ? Create(primaries, chromaticities[6], chromaticities[7], gray: true, description.ToString()) : profile;
    }

    /// <summary>Gets the chromaticities of a profile that <see cref="TryCreate"/> made.</summary>
    /// <param name="profile">A profile.</param>
    /// <returns>The x and y of red, green, blue and white, or <see langword="null"/> when the profile is not, byte for byte, the one of these values.</returns>
    public static float[]? TryGetChromaticities(IccProfile profile)
    {
        var data = profile.Data.Span;
        if (!IccReader.TryGetTag(data, DescriptionTag, out var tag) || tag.Length is <= TextOffset or > TextOffset + MaxTextLength)
            return null;

        var description = Encoding.BigEndianUnicode.GetString(tag[TextOffset..]);
        if (!description.StartsWith(DescriptionPrefix, StringComparison.Ordinal))
            return null;

        var values = description[DescriptionPrefix.Length..].Split(' ');
        var chromaticities = new float[8];
        if (values.Length != chromaticities.Length)
            return null;

        for (var i = 0; i < chromaticities.Length; i++)
        {
            if (!float.TryParse(values[i], NumberStyles.Float, CultureInfo.InvariantCulture, out chromaticities[i]))
                return null;
        }

        var expected = TryCreate(chromaticities, profile.ColorSpace == IccProfileColorSpace.Gray);
        return expected is not null && expected.Data.Span.SequenceEqual(data) ? chromaticities : null;
    }

    private static IccProfile? Create(ReadOnlySpan<double> primaries, double whiteX, double whiteY, bool gray, string description)
        => BuiltInIccProfiles.TryCreate(gray, primaries, whiteX, whiteY, BuiltInIccCurve.Linear, exponent: 1, renderingIntent: 0, description);
}
