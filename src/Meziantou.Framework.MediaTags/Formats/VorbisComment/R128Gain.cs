namespace Meziantou.Framework.MediaTags.Formats.VorbisComment;

/// <summary>
/// The gains of the Opus files (RFC 7845, section 5.2.1): integers in 1/256 dB, relative to the -23 LUFS of EBU R 128.
/// </summary>
internal static class R128Gain
{
    private const double UnitsPerDecibel = 256;

    /// <summary>The difference between the -18 LUFS reference of ReplayGain and the -23 LUFS reference of EBU R 128.</summary>
    private const double ReferenceOffset = 5;

    /// <summary>Reads a gain, relative to the reference of ReplayGain.</summary>
    public static bool TryParse(string value, out double gain)
    {
        // The parser ignores the null characters at the end of the value
        var isValid = short.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var units) && value is not [.., '\0'];
        gain = (units / UnitsPerDecibel) + ReferenceOffset;
        return isValid;
    }

    /// <summary>Formats a gain relative to the reference of ReplayGain, rounded to 1/256 dB.</summary>
    /// <returns><see langword="false"/> when the gain is not a number, or is out of the range of the comment.</returns>
    public static bool TryFormat(double gain, [NotNullWhen(true)] out string? value)
    {
        value = null;
        var units = Math.Round((gain - ReferenceOffset) * UnitsPerDecibel, MidpointRounding.ToEven);
        if (units is not (>= short.MinValue and <= short.MaxValue))
            return false;

        value = ((short)units).ToString(CultureInfo.InvariantCulture);
        return true;
    }
}
